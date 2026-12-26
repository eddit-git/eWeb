"use strict";

const enabled = document.getElementById("enabled");
const strength = document.getElementById("strength");

async function show() {
  const settings = await chrome.storage.local.get({ enabled: true, strength: 92, sites: {} });
  enabled.checked = settings.enabled;
  strength.value = settings.strength;
  const sites = Object.entries(settings.sites).sort();
  document.getElementById("sites").hidden = sites.length === 0;
  document.getElementById("list").replaceChildren(...sites.map(([site, isDark]) => {
    const item = document.createElement("li");
    const button = document.createElement("button");
    button.textContent = "Forget";
    button.setAttribute("aria-label", `Forget ${site}`);
    button.addEventListener("click", async () => {
      delete settings.sites[site];
      await chrome.storage.local.set({ sites: settings.sites });
      show();
    });
    item.append(`${site}: ${isDark ? "dark" : "unchanged"}`, button);
    return item;
  }));
}

enabled.addEventListener("change", () => chrome.storage.local.set({ enabled: enabled.checked }));
strength.addEventListener("change", () => chrome.storage.local.set({ strength: Number(strength.value) }));
show();
