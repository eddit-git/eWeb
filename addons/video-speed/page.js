"use strict";

let settings = { speed: 1, step: 0.25 };
let current = 1;
let timer = 0;
const badge = document.createElement("div");
badge.setAttribute("role", "status");
badge.style.cssText = "position:fixed;top:16px;left:16px;z-index:2147483647;padding:8px 14px;border-radius:8px;background:rgba(11,16,25,.88);color:#e8f0fc;font:600 15px 'Segoe UI',sans-serif;pointer-events:none";

const players = () => [...document.querySelectorAll("video, audio")];

function setSpeed(value, announces) {
  current = Math.min(16, Math.max(0.25, Math.round(value * 100) / 100));
  for (const player of players()) player.playbackRate = current;
  if (!announces) return;
  badge.textContent = `${current}×`;
  // In full screen only what is inside the full-screen element is visible.
  const host = document.fullscreenElement && document.fullscreenElement.tagName !== "VIDEO" ? document.fullscreenElement : document.documentElement;
  host.append(badge);
  clearTimeout(timer);
  timer = setTimeout(() => badge.remove(), 900);
}

chrome.storage.local.get(settings).then(stored => {
  settings = stored;
  current = stored.speed;
});

// Players set their own speed whenever they load something new.
document.addEventListener("play", event => { if (current !== 1 && event.target instanceof HTMLMediaElement) event.target.playbackRate = current; }, true);

window.addEventListener("keydown", event => {
  if (!event.isTrusted || !event.altKey || event.ctrlKey || event.shiftKey || players().length === 0) return;
  const speed = { Period: current + settings.step, Comma: current - settings.step, Digit0: 1 }[event.code];
  if (speed === undefined) return;
  event.preventDefault();
  event.stopImmediatePropagation();
  setSpeed(speed, true);
}, true);

chrome.storage.onChanged.addListener(changes => {
  if (changes.step) settings.step = changes.step.newValue;
  if (changes.speed) setSpeed(changes.speed.newValue, false);
});
