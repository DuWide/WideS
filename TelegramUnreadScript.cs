namespace DevCockpit;

/// <summary>
/// 3.0.1: счётчик непрочитанных Telegram для WideS.
/// Telegram Web не пишет число в заголовок так, как WhatsApp («(3) WhatsApp»): Web K меняет заголовок на
/// «3 notifications» / «3 уведомления» только когда окно неактивно, и раз в секунду мигает обратно;
/// Web A пишет его в своём формате. Поэтому считаем непрочитанные чаты по бейджам списка чатов
/// (без чатов с выключенным звуком — как и сам Telegram) и сообщаем WideS через chrome.webview.postMessage.
/// </summary>
public static class TelegramUnreadScript
{
    public const string Source = """
        (() => {
          'use strict';
          try {
            if (window.top !== window || window.__widesTgUnread) return;
            if (!/(^|\.)telegram\.org$/.test(location.hostname)) return;
            window.__widesTgUnread = true;

            const post = (count) => {
              try {
                if (window.chrome && chrome.webview) chrome.webview.postMessage({ wides: 'tg-unread', count: count });
              } catch (e) { }
            };

            // Web K: бейдж непрочитанных .dialog-subtitle-badge-unread, у строки чата data-peer-id, звук выключен — .is-muted.
            const countK = () => {
              const badges = document.querySelectorAll('.dialog-subtitle-badge-unread');
              const seen = new Set();
              let chats = 0;
              badges.forEach((b) => {
                const row = b.closest('[data-peer-id]');
                if (!row) return;
                if (row.classList.contains('is-muted') || row.querySelector('.is-muted')) return;
                const key = row.dataset.peerId + ':' + (row.dataset.threadId || '');
                if (seen.has(key)) return;
                seen.add(key);
                chats++;
              });
              return chats;
            };

            // Web A: .ChatBadge.unread, строка .ListItem-button с data-peer-id / href, звук выключен — .muted.
            const countA = () => {
              const badges = document.querySelectorAll('.ChatBadge.unread');
              const seen = new Set();
              let chats = 0;
              badges.forEach((b) => {
                if (b.classList.contains('muted')) return;
                const row = b.closest('[data-peer-id], a[href^="#"]') || b;
                if (row.classList && row.classList.contains('muted')) return;
                const key = (row.dataset && row.dataset.peerId) || row.getAttribute('href') || String(chats);
                if (seen.has(key)) return;
                seen.add(key);
                chats++;
              });
              return chats;
            };

            let last = -1;
            const scan = () => {
              try {
                // Список чатов ещё не отрисован (загрузка, экран входа) — ничего не сообщаем.
                const hasList = !!document.querySelector('#chatlist-container, .chatlist, .chat-list, #LeftColumn, .LeftColumn');
                if (!hasList) return;
                const isA = !!document.querySelector('#LeftColumn, .LeftColumn, .ChatBadge') && !document.querySelector('#column-left');
                const count = isA ? countA() : countK();
                if (count !== last) { last = count; post(count); }
              } catch (e) { }
            };

            let queued = false;
            const schedule = () => {
              if (queued) return;
              queued = true;
              setTimeout(() => { queued = false; scan(); }, 400);
            };

            const start = () => {
              if (!document.body) { setTimeout(start, 300); return; }
              new MutationObserver(schedule).observe(document.body, {
                childList: true, subtree: true, characterData: true, attributes: true, attributeFilter: ['class']
              });
              setInterval(scan, 5000);
              scan();
            };
            start();
          } catch (e) { }
        })();
        """;
}
