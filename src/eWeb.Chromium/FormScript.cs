namespace eWeb.Chromium;

/// <summary>
/// Runs in an isolated world of each document. It says which field the user turned to and, when a form is sent, what was
/// typed into it. It changes the page only through eWebFormsFill, which eWeb calls after the user chose what to fill.
/// </summary>
internal static class FormScript
{
    public const string Source = """
        (() => {
          if (globalThis.eWebFormsTurn) return;
          const queue = [];
          let wake = null, target = null, chosen = null, tabbed = 0, last = '', lastAt = 0, knownUser = '';
          const post = message => { if (queue.length < 20) queue.push(message); if (wake) { wake(); wake = null; } };
          globalThis.eWebFormsTurn = async () => {
            if (!queue.length) await new Promise(resolve => wake = resolve);
            return JSON.stringify(queue.splice(0));
          };

          const tokens = {
            'username': 'UserName', 'current-password': 'Password', 'new-password': 'NewPassword',
            'name': 'FullName', 'given-name': 'FirstName', 'family-name': 'LastName', 'organization': 'Company', 'email': 'Email', 'tel': 'Phone', 'tel-national': 'Phone',
            'street-address': 'Street', 'address-line1': 'Street', 'address-line2': 'Street2', 'address-level2': 'City', 'address-level1': 'Region', 'postal-code': 'PostalCode',
            'country': 'Country', 'country-name': 'Country',
            'cc-name': 'CardHolder', 'cc-number': 'CardNumber', 'cc-exp': 'CardExpiry', 'cc-exp-month': 'CardMonth', 'cc-exp-year': 'CardYear',
          };
          // Fields that must never be mistaken for something eWeb fills.
          const never = /one-time-code|otp|captcha|cc-?csc|cvv|cvc|security.?code|kod.?zabezp|search|szukaj|coupon|voucher|kupon|rabat/i;
          const hints = [
            ['CardNumber', /card.?num|cc.?num|numer.?karty|kartennummer|credit.?card/i], ['CardHolder', /card.?holder|name.?on.?card|cc.?name|posiadacz/i],
            ['CardExpiry', /expir|exp.?date|cc.?exp$|data.?wa.no/i],
            ['FirstName', /first.?name|given.?name|fname|forename|^imi|vorname|pr.nom/i], ['LastName', /last.?name|family.?name|lname|surname|nazwisko|nachname/i],
            ['Company', /company|organi[sz]ation|^firma|nazwa.?firmy|unternehmen/i], ['Email', /e-?mail/i], ['Phone', /phone|mobile|^tel|telefon|kom.rk/i],
            ['Street2', /address.?(line)?.?2|apartment|suite|mieszkani/i], ['Street', /street|address.?(line)?.?1|^address$|ulica|adres$|stra.e/i],
            ['PostalCode', /post.?code|postal|^zip|kod.?poczt|plz/i], ['City', /^city|town|miasto|miejscowo|^ort$|stadt/i], ['Region', /^state$|province|region|wojew/i],
            ['Country', /country|^kraj|^land$/i], ['FullName', /full.?name|^name$|your.?name|imi.*nazwisko/i],
          ];
          const userHint = /user|login|e-?mail|account|konto|u.ytkownik|benutzer|identifier|phone|telefon/i;
          const loginHint = /log.?in|sign.?in|auth|zaloguj|logowanie|anmeld|session/i;

          const isShown = element => element.getClientRects().length > 0 && getComputedStyle(element).visibility !== 'hidden';
          const isText = element => element instanceof HTMLInputElement && ['text', 'email', 'tel', 'password', 'number', ''].includes((element.getAttribute('type') || '').toLowerCase())
            || element instanceof HTMLSelectElement;
          const textOf = element => [element.name, element.id, element.getAttribute('aria-label'), element.placeholder].map(t => (t || '').slice(0, 100));
          const labelOf = element => element.labels && element.labels[0] ? element.labels[0].textContent.trim().slice(0, 100) : '';

          // Pages without a form element are read as the smallest part that holds a password field, or as one whole.
          const scopeOf = element => {
            if (element.form) return element.form;
            const root = element.getRootNode();
            for (let part = element.parentElement; part; part = part.parentElement) if (part.querySelector('input[type=password]')) return part;
            return root;
          };
          const fieldsOf = scope => [...(scope instanceof HTMLFormElement ? scope.elements : scope.querySelectorAll('input,select'))].filter(e => isText(e) && isShown(e) && !e.disabled).slice(0, 200);

          const kindsOf = scope => {
            const fields = fieldsOf(scope), kinds = new Map();
            const passwords = fields.filter(f => f.type === 'password');
            for (const field of fields) {
              const names = textOf(field), auto = (field.getAttribute('autocomplete') || '').toLowerCase().split(/\s+/).pop();
              const isNever = never.test(auto) || names.some(n => never.test(n)) || never.test(labelOf(field));
              if (field.type === 'password') {
                if (isNever) continue;
                // Two password fields ask for the same new one twice. With three, the first is the old one.
                const isNew = auto === 'new-password' || auto !== 'current-password' && (passwords.length === 2 || passwords.length > 2 && field !== passwords[0]);
                kinds.set(field, isNew ? 'NewPassword' : 'Password');
              }
              else if (tokens[auto]) kinds.set(field, tokens[auto]);
              else if (!isNever) {
                const hint = hints.find(([, pattern]) => names.some(n => pattern.test(n)) || pattern.test(labelOf(field)));
                if (hint) kinds.set(field, hint[0]);
                else if (field.type === 'email') kinds.set(field, 'Email');
                else if (field.type === 'tel') kinds.set(field, 'Phone');
              }
            }
            const isUser = f => !(f instanceof HTMLSelectElement) && f.type !== 'password' && f.type !== 'number';
            if (![...kinds.values()].includes('UserName')) {
              if (passwords.length) {
                const before = fields.slice(0, fields.indexOf(passwords[0])).filter(isUser);
                const user = before.reverse().find(f => ['Email', 'Phone', undefined].includes(kinds.get(f)) && !textOf(f).some(n => never.test(n)));
                // A sign-up form asks for more than a name, and its e-mail field is also useful for an address.
                if (user) kinds.set(user, 'UserName');
              }
              else {
                // Sites that ask for the password on the next page.
                const users = fields.filter(isUser);
                const about = [location.pathname, scope.id, scope.className, scope instanceof HTMLFormElement ? scope.getAttribute('action') : ''].join(' ');
                if (users.length === 1 && textOf(users[0]).concat(labelOf(users[0])).some(n => userHint.test(n)) && loginHint.test(about)) kinds.set(users[0], 'UserName');
              }
            }
            return kinds;
          };

          const boundsOf = element => {
            const box = element.getBoundingClientRect();
            let { left, top } = box;
            // Frames of the same site know where they are in the page around them.
            try {
              for (let view = window; view !== view.top; view = view.parent) {
                const frame = view.frameElement.getBoundingClientRect();
                left += frame.left + view.frameElement.clientLeft; top += frame.top + view.frameElement.clientTop;
              }
            } catch { return null; }
            return { x: left, y: top, width: box.width, height: box.height };
          };

          const announce = element => {
            if (!isText(element) || element.readOnly || element.disabled) return hide();
            const kinds = kindsOf(scopeOf(element)), kind = kinds.get(element), bounds = boundsOf(element);
            if (!kind || !bounds) return hide();
            // Remembered after the field is left too, because choosing in eWeb can take the keyboard away from the page.
            target = chosen = element;
            post({ type: 'focus', kind, form: [...new Set(kinds.values())], ...bounds });
          };
          const hide = () => { if (target) { target = null; post({ type: 'leave' }); } };
          const origin = event => event.composedPath()[0];

          // Only real input counts. A page moving the focus by itself must not bring up saved accounts.
          addEventListener('click', event => { if (event.isTrusted && event.detail > 0) announce(origin(event)); }, true);
          addEventListener('focusin', event => { if (event.isTrusted && performance.now() - tabbed < 300) announce(origin(event)); else if (origin(event) !== target) hide(); }, true);
          addEventListener('keydown', event => {
            if (!event.isTrusted) return;
            if (event.key === 'Tab') tabbed = performance.now();
            else if (event.key === 'ArrowDown' && isText(origin(event)) && origin(event) !== target) announce(origin(event));
            else if (event.key === 'Escape') hide();
            else if (event.key === 'Enter' && origin(event) instanceof HTMLInputElement) capture(scopeOf(origin(event)));
          }, true);
          addEventListener('input', event => { if (event.isTrusted) hide(); }, true);
          addEventListener('blur', event => { if (event.target === window || event.target === target) hide(); }, true);
          addEventListener('scroll', hide, { capture: true, passive: true });
          addEventListener('resize', hide);

          const capture = scope => {
            const kinds = [...kindsOf(scope)];
            const value = kind => kinds.filter(([f, k]) => k === kind && f.value).map(([f]) => f.value).pop();
            const user = value('UserName') || value('Email') || '';
            const password = value('NewPassword') || value('Password');
            if (user) knownUser = user;
            if (!password) return;
            const key = user + '\n' + password;
            if (key === last && performance.now() - lastAt < 3000) return;
            last = key; lastAt = performance.now();
            post({ type: 'login', user: (user || knownUser).slice(0, 500), password: password.slice(0, 1000) });
          };
          addEventListener('submit', event => { if (event.isTrusted) capture(origin(event)); }, true);
          addEventListener('click', event => {
            const button = event.isTrusted && origin(event).closest && origin(event).closest('button, input[type=submit], input[type=button], [role=button], a');
            // The eye that shows a password is a button too, and it is pressed before the password is complete.
            const label = button ? (button.value || '') + (button.textContent || '').trim() : '';
            if (button && (button.type === 'submit' || label && !/show|hide|poka|ukry|anzeig|ausblend|afficher|masquer/i.test(label))) capture(scopeOf(button));
          }, true);

          // Many sites build their sign-in form some time after the page has loaded.
          const findPassword = () => [...document.querySelectorAll('input[type=password]')].find(isShown);
          let announced = window !== top;
          const look = () => { if (!announced && findPassword()) { announced = true; post({ type: 'form' }); } };
          addEventListener('DOMContentLoaded', look);
          addEventListener('load', () => { look(); setTimeout(look, 1000); setTimeout(look, 4000); });
          look();

          const write = (element, value) => {
            if (element instanceof HTMLSelectElement) {
              const same = text => text.trim().toLowerCase() === value.toLowerCase() || /^\d+$/.test(value) && /^\d+$/.test(text.trim()) && (+text === +value || +text === +value % 100 && text.trim().length === 2);
              const option = [...element.options].find(o => same(o.value) || same(o.text));
              if (!option) return false;
              element.value = option.value;
            }
            else {
              if (element.maxLength > 0 && value.length > element.maxLength) return false;
              element.focus({ preventScroll: true });
              element.value = value;
            }
            for (const name of ['input', 'change']) element.dispatchEvent(new Event(name, { bubbles: true, composed: true }));
            return true;
          };

          // The document says here, at the moment of filling, whose it is. A sandboxed frame answers "null".
          globalThis.eWebFormsFill = (expected, values, submits) => {
            if (self.origin !== expected) return 'origin';
            const element = chosen || findPassword();
            if (!element || !element.isConnected) return 'gone';
            const scope = scopeOf(element);
            // A secure page that sends its form over an open connection would give everything away.
            if (scope instanceof HTMLFormElement && location.protocol === 'https:' && new URL(scope.getAttribute('action') || '', document.baseURI).protocol === 'http:') return 'insecure';
            let count = 0;
            for (const [field, kind] of kindsOf(scope)) if (values[kind] && !field.readOnly && isShown(field) && write(field, values[kind])) count++;
            target = chosen = null;
            if (!count) return 'nothing';
            if (submits && scope instanceof HTMLFormElement) scope.requestSubmit();
            return 'filled';
          };
        })();
        """;
}
