using Microsoft.Web.WebView2.Core;

namespace eWeb.Chromium;

/// <summary>
/// Shows a minimalist Picture-in-Picture button on any HTML5 video only while the user is interacting with the player,
/// hiding automatically when pointer activity stops or the player hides its own controls.
/// </summary>
internal sealed class PipAgent
{
    private const string Script = """
        (() => {
          if (window.__ewebPipInstalled) return;
          window.__ewebPipInstalled = true;

          let host = null;
          let btn = null;
          let activeVideo = null;
          let hideTimer = 0;
          let lastMove = 0;
          let btnHovered = false;

          function ensureButton() {
            if (host && host.isConnected) return btn;
            host = document.createElement('div');
            host.setAttribute('data-eweb-pip', '1');
            host.style.cssText = 'position:fixed;z-index:2147483646;pointer-events:none;top:0;left:0;width:0;height:0;';
            const shadow = host.attachShadow({ mode: 'closed' });
            const style = document.createElement('style');
            style.textContent = `
              button {
                position: fixed;
                display: flex;
                align-items: center;
                justify-content: center;
                width: 30px;
                height: 30px;
                padding: 0;
                border: 1px solid rgba(255,255,255,0.18);
                border-radius: 8px;
                background: rgba(15, 18, 26, 0.72);
                backdrop-filter: blur(8px);
                color: rgba(255,255,255,0.92);
                cursor: pointer;
                opacity: 0;
                pointer-events: none;
                transform: scale(0.94);
                transition: opacity 0.16s ease, transform 0.16s ease, background 0.16s ease;
                box-shadow: 0 4px 12px rgba(0,0,0,0.35);
              }
              button.visible {
                opacity: 0.88;
                pointer-events: auto;
                transform: scale(1);
              }
              button.visible:hover {
                opacity: 1;
                background: rgba(28, 34, 48, 0.92);
                border-color: rgba(255,255,255,0.35);
              }
              svg { width: 15px; height: 15px; fill: none; stroke: currentColor; stroke-width: 1.8; stroke-linecap: round; stroke-linejoin: round; }
            `;
            btn = document.createElement('button');
            btn.type = 'button';
            btn.title = 'Picture-in-Picture (Ctrl+I)';
            btn.innerHTML = '<svg viewBox="0 0 24 24"><rect x="3" y="4" width="18" height="14" rx="2"/><rect x="12" y="10" width="7" height="5" rx="1" fill="currentColor" stroke="none"/></svg>';
            btn.addEventListener('mouseenter', () => { btnHovered = true; clearTimeout(hideTimer); });
            btn.addEventListener('mouseleave', () => { btnHovered = false; scheduleHide(900); });
            btn.addEventListener('mousedown', e => { e.stopPropagation(); e.preventDefault(); });
            btn.addEventListener('click', async e => {
              e.stopPropagation();
              e.preventDefault();
              try {
                if (document.pictureInPictureElement) {
                  await document.exitPictureInPicture();
                } else if (activeVideo && !activeVideo.disablePictureInPicture) {
                  await activeVideo.requestPictureInPicture();
                }
              } catch {}
              hide();
            });
            shadow.append(style, btn);
            (document.documentElement || document.body)?.appendChild(host);
            return btn;
          }

          function hide() {
            clearTimeout(hideTimer);
            if (btn) btn.classList.remove('visible');
          }

          function scheduleHide(ms) {
            clearTimeout(hideTimer);
            hideTimer = setTimeout(() => { if (!btnHovered) hide(); }, ms);
          }

          function isYouTubeControlsHidden(video) {
            const player = video.closest?.('#movie_player');
            return !!(player && player.classList.contains('ytp-autohide'));
          }

          function findVideoAt(x, y) {
            const videos = document.querySelectorAll('video');
            let best = null;
            let bestArea = 0;
            for (const v of videos) {
              if (v.readyState === 0 || v.disablePictureInPicture) continue;
              const r = v.getBoundingClientRect();
              if (r.width < 200 || r.height < 120) continue;
              if (x < r.left || x > r.right || y < r.top || y > r.bottom) continue;
              const area = r.width * r.height;
              if (area > bestArea) { bestArea = area; best = v; }
            }
            return best;
          }

          function positionAndShow(video) {
            const r = video.getBoundingClientRect();
            if (r.width < 200 || r.height < 120 || r.bottom < 0 || r.top > innerHeight) { hide(); return; }
            const b = ensureButton();
            const top = Math.max(8, Math.min(innerHeight - 40, r.top + 12));
            const left = Math.max(8, Math.min(innerWidth - 40, r.right - 44));
            b.style.top = top + 'px';
            b.style.left = left + 'px';
            b.classList.add('visible');
            scheduleHide(2200);
          }

          document.addEventListener('pointermove', e => {
            const now = performance.now();
            if (now - lastMove < 70) return;
            lastMove = now;
            if (btnHovered) return;
            const video = findVideoAt(e.clientX, e.clientY);
            if (!video) {
              if (activeVideo) { activeVideo = null; hide(); }
              return;
            }
            activeVideo = video;
            positionAndShow(video);
          }, { passive: true, capture: true });

          document.addEventListener('scroll', () => { if (activeVideo) hide(); }, { passive: true, capture: true });
          document.addEventListener('pointerleave', () => { activeVideo = null; hide(); }, { passive: true });

          // Watch YouTube's ytp-autohide class so the PiP button disappears in sync with YT's own controls.
          const ytObserver = new MutationObserver(() => {
            if (activeVideo && !btnHovered && isYouTubeControlsHidden(activeVideo)) hide();
          });
          const attachYt = () => {
            const mp = document.getElementById('movie_player');
            if (mp) ytObserver.observe(mp, { attributes: true, attributeFilter: ['class'] });
          };
          if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', attachYt, { once: true });
          else attachYt();
        })();
        """;

    public Task InstallAsync(CoreWebView2 core) => core.AddScriptToExecuteOnDocumentCreatedAsync(Script);
}
