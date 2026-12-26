"use strict";

const area = video => {
  const box = video.getBoundingClientRect();
  return box.width * box.height;
};

async function toggle() {
  if (document.pictureInPictureElement) {
    await document.exitPictureInPicture();
    return;
  }
  // What is playing matters more than what is big.
  const videos = [...document.querySelectorAll("video")].filter(video => video.readyState > 0 && video.videoWidth > 0);
  const video = videos.sort((a, b) => (b.paused ? 0 : 1) - (a.paused ? 0 : 1) || area(b) - area(a))[0];
  if (!video) return;
  // Some sites forbid this without having a reason that concerns the viewer.
  video.disablePictureInPicture = false;
  await video.requestPictureInPicture();
}

window.addEventListener("keydown", event => {
  if (!event.isTrusted || !event.altKey || event.ctrlKey || event.shiftKey || event.code !== "KeyP") return;
  if (!document.pictureInPictureElement && !document.querySelector("video")) return;
  event.preventDefault();
  event.stopImmediatePropagation();
  toggle().catch(error => console.warn("Floating Video:", error.message));
}, true);
