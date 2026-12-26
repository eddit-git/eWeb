"use strict";

chrome.storage.local.get({ speed: 1, step: 0.25 }).then(settings => {
  for (const name of ["speed", "step"]) {
    const list = document.getElementById(name);
    list.value = String(settings[name]);
    list.addEventListener("change", () => chrome.storage.local.set({ [name]: Number(list.value) }));
  }
});
