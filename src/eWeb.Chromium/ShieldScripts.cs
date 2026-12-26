using eWeb.Core;

namespace eWeb.Chromium;

/// <summary>
/// Hides elements. Reports which classes and ids a document uses, and applies the rules that come back.
/// Runs in an isolated world, so the page cannot reach anything defined here.
/// </summary>
internal static class HidingScript
{
    public const string Source = """
        (() => {
            'use strict';
            if (globalThis.eWebShieldTurn) return;
            const seen = new Set(), sheets = [], procedures = [];
            let pending = [], timer = 0, ask = null;

            const collect = element => {
                const add = name => {
                    if (name.length < 2 || name.length > 200 || seen.has(name) || seen.size > 50000) return;
                    seen.add(name);
                    pending.push(name);
                };
                if (element.id) add('#' + element.id);
                for (const name of element.classList) add('.' + name);
            };
            const collectTree = root => {
                if (root.nodeType !== 1) return;
                collect(root);
                for (const element of root.querySelectorAll('[id],[class]')) collect(element);
            };
            const send = () => {
                if (!ask || !pending.length) return;
                const answer = ask;
                ask = null;
                answer(JSON.stringify(pending.splice(0, 2000)));
            };
            const attachSheets = () => {
                if (sheets.every(s => document.adoptedStyleSheets.includes(s))) return;
                document.adoptedStyleSheets = [...document.adoptedStyleSheets.filter(s => !sheets.includes(s)), ...sheets];
            };
            const schedule = () => { timer ||= setTimeout(() => { timer = 0; send(); attachSheets(); runProcedures(); }, 40); };

            const toTest = text => {
                const expression = /^\/(.+)\/([a-z]*)$/s.exec(text);
                if (expression) { const r = new RegExp(expression[1], expression[2].replace(/[gy]/g, '')); return value => r.test(value); }
                return value => value.includes(text);
            };
            const steps = {
                'css': argument => {
                    const isRelative = /^\s*[>+~]/.test(argument);
                    const isDescendant = /^\s/.test(argument);
                    return (elements, isFirst) => {
                        if (isFirst) return [...document.querySelectorAll(argument)];
                        if (!isRelative && !isDescendant) return elements.filter(e => e.matches(argument.startsWith(':') || /^[.#[]/.test(argument) ? argument : '*' + argument));
                        return elements.flatMap(e => [.../^\s*[+~]/.test(argument) ? (e.parentElement?.querySelectorAll(':scope > *' + argument) ?? []) : e.querySelectorAll(':scope ' + argument)]);
                    };
                },
                'has-text': argument => { const test = toTest(argument); return elements => elements.filter(e => test(e.textContent)); },
                'min-text-length': argument => elements => elements.filter(e => e.textContent.length >= +argument),
                'matches-css': argument => {
                    const at = argument.indexOf(':'), name = argument.slice(0, at).trim(), wanted = argument.slice(at + 1).trim();
                    const test = wanted.startsWith('/') ? toTest(wanted) : value => value === wanted;
                    return elements => elements.filter(e => test(getComputedStyle(e).getPropertyValue(name)));
                },
                'upward': argument => /^\d+$/.test(argument)
                    ? elements => elements.map(e => { for (let i = +argument; i > 0 && e; i--) e = e.parentElement; return e; }).filter(Boolean)
                    : elements => elements.map(e => e.parentElement?.closest(argument)).filter(Boolean),
            };
            const runProcedures = () => {
                for (const procedure of procedures) {
                    try {
                        let elements = [];
                        procedure.forEach((step, i) => { elements = [...new Set(step(elements, i === 0))]; });
                        for (const element of elements) element.style.setProperty('display', 'none', 'important');
                    }
                    catch { procedure.length = 0; }
                }
            };

            // Applies an answer and returns the next question once there is one.
            globalThis.eWebShieldTurn = answer => {
                if (answer.css) {
                    const sheet = new CSSStyleSheet();
                    sheet.replaceSync(answer.css);
                    sheets.push(sheet);
                    attachSheets();
                }
                for (const procedure of answer.procedures) {
                    try { procedures.push(procedure.map(([kind, argument]) => steps[kind](argument))); }
                    catch { }
                }
                runProcedures();
                return new Promise(resolve => { ask = resolve; send(); });
            };

            if (document.documentElement) collectTree(document.documentElement);
            new MutationObserver(changes => {
                for (const change of changes) {
                    if (change.type === 'attributes') collect(change.target);
                    else for (const node of change.addedNodes) collectTree(node);
                }
                if (pending.length || procedures.length) schedule();
            }).observe(document, { childList: true, subtree: true, attributes: true, attributeFilter: ['class', 'id'] });
        })();

        """;
}

/// <summary>
/// Experimental changes to what a page can measure. These run inside the page, so a determined page can notice them.
/// Values are constant or derived from the content, never random per call, because changing answers are themselves a mark.
/// </summary>
internal static class FingerprintScript
{
    public static string? Build(ShieldEngineOptions options, int seed)
    {
        var parts = "";
        if (options.HidesHardware) parts += Hardware;
        if (options.HidesGraphicsCard) parts += Graphics;
        if (options.AltersCanvas) parts += Canvas.Replace("$SEED$", seed.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return parts.Length == 0 ? null : $"(() => {{ 'use strict';\n{parts}\n}})();";
    }

    private const string Hardware = """
        if ('deviceMemory' in Navigator.prototype)
            Object.defineProperty(Navigator.prototype, 'deviceMemory', { get() { return 8; }, configurable: true, enumerable: true });

        """;

    private const string Graphics = """
        for (const type of [globalThis.WebGLRenderingContext, globalThis.WebGL2RenderingContext]) {
            if (!type) continue;
            const original = type.prototype.getParameter;
            type.prototype.getParameter = function getParameter(name) {
                const value = original.call(this, name);
                // UNMASKED_VENDOR_WEBGL and UNMASKED_RENDERER_WEBGL
                return value === null ? value : name === 0x9245 ? 'Google Inc.' : name === 0x9246 ? 'ANGLE (Direct3D11)' : value;
            };
        }

        """;

    private const string Canvas = """
        {
            let key = $SEED$;
            for (const c of location.hostname) key = Math.imul(key ^ c.charCodeAt(0), 16777619) >>> 0;
            const read = CanvasRenderingContext2D.prototype.getImageData;
            const alter = image => {
                const data = image.data;
                // About one pixel in 64, always the same ones for the same size, and only where something was drawn.
                let state = (key ^ Math.imul(image.width, 31) ^ image.height) >>> 0 || 1;
                for (let i = 0; i < data.length; i += 4) {
                    state ^= state << 13; state >>>= 0; state ^= state >>> 17; state ^= state << 5; state >>>= 0;
                    if ((state & 63) === 0 && data[i + 3] !== 0) data[i + (state >>> 8) % 3] ^= 1;
                }
                return image;
            };
            CanvasRenderingContext2D.prototype.getImageData = function getImageData(...args) { return alter(read.apply(this, args)); };
            const copy = source => {
                if (!source.width || !source.height) return source;
                const result = document.createElement('canvas');
                result.width = source.width;
                result.height = source.height;
                const context = result.getContext('2d');
                context.drawImage(source, 0, 0);
                context.putImageData(alter(read.call(context, 0, 0, result.width, result.height)), 0, 0);
                return result;
            };
            for (const name of ['toDataURL', 'toBlob']) {
                const original = HTMLCanvasElement.prototype[name];
                HTMLCanvasElement.prototype[name] = { [name](...args) { return original.apply(copy(this), args); } }[name];
            }
        }

        """;
}
