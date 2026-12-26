"use strict";

const style = document.createElement("style");
style.textContent = "*, *::before, *::after { user-select: text !important; -webkit-user-select: text !important; }";
let sites = [];
let isOn = false;

function update() {
  isOn = sites.includes(location.hostname);
  if (isOn) (document.head ?? document.documentElement).append(style);
  else style.remove();
}

// Runs before the listeners of the page, and keeps the event from them. What the browser does with it stays the same.
for (const name of ["copy", "cut", "contextmenu", "selectstart", "dragstart"])
  window.addEventListener(name, event => { if (isOn) event.stopImmediatePropagation(); }, true);

window.addEventListener("keydown", event => {
  if (!event.isTrusted || !event.altKey || !event.shiftKey || event.ctrlKey || event.code !== "KeyC") return;
  event.preventDefault();
  chrome.storage.local.set({ sites: isOn ? sites.filter(site => site !== location.hostname) : [...sites, location.hostname] });
}, true);

chrome.storage.local.get({ sites: [] }).then(stored => {
  sites = stored.sites;
  update();
});

chrome.storage.onChanged.addListener(changes => {
  if (!changes.sites) return;
  sites = changes.sites.newValue ?? [];
  update();
});
