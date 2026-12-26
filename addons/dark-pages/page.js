"use strict";

const defaults = { enabled: true, strength: 92, sites: {} };
const style = document.createElement("style");
let settings = defaults;

/** Whether the page is bright. A page without a background of its own is white. */
function isBright() {
  for (const element of [document.body, document.documentElement]) {
    const match = element && getComputedStyle(element).backgroundColor.match(/[\d.]+/g);
    if (!match) continue;
    const [red, green, blue, alpha = 1] = match.map(Number);
    if (alpha > 0.1) return (0.299 * red + 0.587 * green + 0.114 * blue) / 255 > 0.5;
  }
  return !matchMedia("(prefers-color-scheme: dark)").matches || !/dark/.test(getComputedStyle(document.documentElement).colorScheme);
}

function update() {
  style.remove();
  if (!document.body) return;
  const choice = settings.sites[location.hostname];
  if (choice === false || (choice !== true && (!settings.enabled || !isBright()))) return;
  style.textContent = `
    html { background: #fff !important; filter: invert(${settings.strength}%) hue-rotate(180deg) !important; }
    img, video, picture, canvas, embed, object, svg image, [style*="background-image"] { filter: invert(100%) hue-rotate(180deg) !important; }
    picture img, [style*="background-image"] img { filter: none !important; }`;
  document.documentElement.append(style);
}

chrome.storage.local.get(defaults).then(stored => {
  settings = stored;
  if (document.body) update();
  else new MutationObserver((_, observer) => {
    if (!document.body) return;
    observer.disconnect();
    update();
  }).observe(document.documentElement, { childList: true });
  document.addEventListener("DOMContentLoaded", update);
  window.addEventListener("load", update);
});

chrome.storage.onChanged.addListener(changes => {
  settings = { ...settings, ...Object.fromEntries(Object.entries(changes).map(([name, change]) => [name, change.newValue ?? defaults[name]])) };
  update();
});

window.addEventListener("keydown", event => {
  if (!event.isTrusted || !event.altKey || !event.shiftKey || event.ctrlKey || event.code !== "KeyD") return;
  event.preventDefault();
  chrome.storage.local.set({ sites: { ...settings.sites, [location.hostname]: !style.isConnected } });
}, true);
