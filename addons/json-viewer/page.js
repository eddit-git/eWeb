"use strict";

(() => {
  if (!/^(application|text)\/([\w.+-]+\+)?json$/.test(document.contentType)) return;
  const source = document.querySelector("body > pre")?.textContent ?? document.body?.textContent ?? "";
  // A very large tree would freeze the page.
  if (source.length > 20_000_000) return;
  let data;
  try { data = JSON.parse(source); }
  catch { return; }

  const create = (tag, className, text) => {
    const element = document.createElement(tag);
    if (className) element.className = className;
    if (text !== undefined) element.textContent = text;
    return element;
  };

  function createValue(value) {
    const type = value === null ? "null" : typeof value;
    const element = create("span", `eweb-json-${type}`, type === "string" ? JSON.stringify(value) : String(value));
    if (type !== "string" || !/^https?:\/\/\S+$/.test(value)) return element;
    const link = create("a", "eweb-json-string", JSON.stringify(value));
    link.href = value;
    link.rel = "noreferrer";
    return link;
  }

  function createNode(key, value, depth) {
    const label = key === null ? [] : [create("span", "eweb-json-key", typeof key === "number" ? `${key}` : JSON.stringify(key)), ": "];
    if (value === null || typeof value !== "object") {
      const line = create("div", "eweb-json-line");
      line.append(...label, createValue(value));
      return line;
    }
    const isList = Array.isArray(value);
    const entries = isList ? value.map((item, index) => [index, item]) : Object.entries(value);
    const node = create("details", "eweb-json-node");
    const title = create("summary");
    title.append(...label, create("span", "eweb-json-count", isList ? `[ ${entries.length} ]` : `{ ${entries.length} }`));
    node.append(title);
    // Children are created when they are first needed, so that large files open at once.
    let shown = 0;
    const showMore = () => {
      const more = node.querySelector(":scope > button");
      more?.remove();
      node.append(...entries.slice(shown, shown + 500).map(([name, item]) => createNode(name, item, depth + 1)));
      shown += 500;
      if (shown >= entries.length) return;
      const button = create("button", "eweb-json-more", `Show more (${entries.length - shown} left)`);
      button.addEventListener("click", showMore);
      node.append(button);
    };
    node.addEventListener("toggle", () => { if (node.open && shown === 0) showMore(); });
    if (depth < 2 && entries.length <= 200) {
      showMore();
      node.open = true;
    }
    return node;
  }

  const bar = create("header");
  const tree = create("main");
  const raw = create("pre", "", source);
  raw.hidden = true;
  const setOpen = isOpen => {
    const nodes = [...tree.querySelectorAll("details")];
    // The first level stays visible.
    for (const node of nodes.slice(isOpen ? 0 : 1)) node.open = isOpen;
  };
  const addButton = (text, run) => {
    const button = create("button", "", text);
    button.addEventListener("click", () => run(button));
    bar.append(button);
  };
  addButton("Unfold one more level", () => setOpen(true));
  addButton("Fold all", () => setOpen(false));
  addButton("Show original", button => {
    raw.hidden = !raw.hidden;
    tree.hidden = !raw.hidden;
    button.textContent = raw.hidden ? "Show original" : "Show tree";
  });
  addButton("Copy formatted", async button => {
    await navigator.clipboard.writeText(JSON.stringify(data, null, 2)).then(() => { button.textContent = "Copied"; }, () => { button.textContent = "Copying is not allowed here"; });
    setTimeout(() => { button.textContent = "Copy formatted"; }, 1500);
  });

  tree.append(createNode(null, data, 0));
  document.documentElement.classList.add("eweb-json");
  document.body.replaceChildren(bar, tree, raw);
})();
