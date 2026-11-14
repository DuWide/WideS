namespace DevCockpit;

/// <summary>
/// 2.2.0: компактный режим WhatsApp Web и Telegram Web (K) для узкого окна WideS — как на телефоне:
/// либо список чатов, либо открытый чат на всю ширину с кнопкой «назад». Скрипт внедряется в каждую
/// страницу сервиса; WideS включает режим вызовом window.__wides.setCompact(true|false) по ширине окна.
/// Если нужного элемента на странице нет, скрипт ничего не делает.
/// </summary>
public static class MessengerCompactScript
{
    public const string Source = """
        (() => {
          'use strict';
          try {
            if (window.top !== window || window.__wides) return;
            const host = location.hostname;
            const site = /(^|\.)telegram\.org$/.test(host) ? 'tg' : /(^|\.)whatsapp\.com$/.test(host) ? 'wa' : null;
            if (!site) return;

            const KEY = 'wides-compact';
            const state = { compact: false, view: 'list', main: undefined, hash: location.hash, queued: false, styled: false };
            try { state.compact = sessionStorage.getItem(KEY) === '1'; } catch (e) { }

            const P = 'html[data-wides-compact]';
            const L = P + '[data-wides-view="list"]';
            const C = P + '[data-wides-view="chat"]';
            const css = site === 'tg' ? [
              // Telegram Web K: список или чат на всю ширину; папки — только в режиме списка.
              `${C} .folders-sidebar, ${C} #column-left { display: none !important; }`,
              // Центровка чата у Telegram считается от ширины левых колонок — в режиме чата их нет.
              `${C} { --folders-sidebar-offset: 0px !important; --left-column-width: 0px !important; --chat-width: min(calc(100vw - 32px), 728px) !important; }`,
              `${C} #column-center { flex: 1 1 auto !important; width: auto !important; max-width: none !important; transform: none !important; }`,
              `${C} #column-center .topbar .sidebar-close-button { display: none !important; }`,
              `${C} #column-center .topbar .chat-info-container { padding-inline-start: 44px !important; }`,
              `${L} #column-center, ${L} #column-right { display: none !important; }`,
              `${L} #column-left { position: relative !important; transform: none !important; inset: auto !important; opacity: 1 !important;` +
                ` flex: 1 1 auto !important; width: auto !important; max-width: none !important; margin-inline-end: var(--page-chats-padding, 8px) !important; }`,
              `${L} #column-left.is-collapsed .item-main, ${L} #column-left.is-collapsed .item-secondary { width: auto !important; }`,
              `${L} #column-left.is-collapsed #chatlist-container .chatlist-chat .row-row { display: flex !important; }`,
              `${L} #column-left.is-collapsed #chatlist-container .chatlist { width: auto !important; padding: 0 .25rem !important; }`,
              `${L} #column-left.is-collapsed .main-search-sidebar-header .input-search { display: flex !important; }`,
              `${L} #column-left.is-collapsed .sidebar-header-search-trigger { display: none !important; }`
            ] : [
              // WhatsApp Web: колонки помечаются скриптом (классы у WhatsApp меняются), стили — по своим атрибутам.
              `${P} [data-wides-wa-anc], ${P} [data-wides-wa="host"] { min-width: 0 !important; }`,
              `${P} [data-wides-wa="host"] { display: flex !important; }`,
              `${L} [data-wides-wa="main"] { display: none !important; }`,
              `${L} [data-wides-wa="list"] { flex: 1 1 auto !important; max-width: none !important; width: auto !important; min-width: 0 !important; }`,
              `${C} [data-wides-wa="list"], ${C} [data-wides-wa="nav"] { display: none !important; }`,
              `${C} [data-wides-wa="main"] { flex: 1 1 auto !important; max-width: none !important; width: auto !important; min-width: 0 !important; }`,
              `${C} #main header { padding-inline-start: 52px !important; }`
            ];
            css.push(
              `#wides-back { display: none; position: fixed; z-index: 2147483000; top: ${site === 'tg' ? 18 : 12}px; left: ${site === 'tg' ? 14 : 8}px;` +
                ' width: 36px; height: 36px; border: 0; border-radius: 18px; padding: 0; cursor: pointer; align-items: center; justify-content: center;' +
                ' background: rgba(127,127,127,.16); color: inherit; }',
              '#wides-back:hover { background: rgba(127,127,127,.28); }',
              `${C} #wides-back { display: flex; }`
            );

            function addStyle() {
              if (state.styled) return;
              const text = css.join('\n');
              try {
                const sheet = new CSSStyleSheet();
                sheet.replaceSync(text);
                document.adoptedStyleSheets = [...document.adoptedStyleSheets, sheet];
                state.styled = true;
                return;
              } catch (e) { }
              const parent = document.head || document.documentElement;
              if (!parent) return;
              const style = document.createElement('style');
              style.id = 'wides-compact-style';
              style.textContent = text;
              parent.appendChild(style);
              state.styled = true;
            }

            function backButton() {
              let b = document.getElementById('wides-back');
              if (b || !document.body) return b;
              b = document.createElement('button');
              b.id = 'wides-back';
              b.type = 'button';
              b.title = 'К списку чатов';
              b.setAttribute('aria-label', 'К списку чатов');
              const ns = 'http://www.w3.org/2000/svg';
              const svg = document.createElementNS(ns, 'svg');
              svg.setAttribute('viewBox', '0 0 24 24');
              svg.setAttribute('width', '20');
              svg.setAttribute('height', '20');
              const path = document.createElementNS(ns, 'path');
              path.setAttribute('d', 'M15 18l-6-6 6-6');
              path.setAttribute('fill', 'none');
              path.setAttribute('stroke', 'currentColor');
              path.setAttribute('stroke-width', '2.2');
              path.setAttribute('stroke-linecap', 'round');
              path.setAttribute('stroke-linejoin', 'round');
              svg.appendChild(path);
              b.appendChild(svg);
              b.addEventListener('click', e => { e.preventDefault(); e.stopPropagation(); setView('list'); }, true);
              document.body.appendChild(b);
              return b;
            }

            function chatOpen() {
              if (site === 'wa') return !!document.getElementById('main');
              return location.hash.length > 1 || !!document.querySelector('#column-center .topbar:not(.hide)');
            }

            // WhatsApp: ищем колонку со списком (#side) и соседнюю колонку чата по расположению, без классов.
            function tagWhatsApp() {
              const side = document.getElementById('side');
              if (!side) return;
              const tagged = document.querySelector('[data-wides-wa="list"]');
              if (tagged && tagged.isConnected && tagged.contains(side) && document.querySelector('[data-wides-wa="main"]')) return;
              document.querySelectorAll('[data-wides-wa],[data-wides-wa-anc]').forEach(n => { n.removeAttribute('data-wides-wa'); n.removeAttribute('data-wides-wa-anc'); });
              let col = side;
              let main = null;
              while (col.parentElement && col.parentElement !== document.body && col.id !== 'app') {
                const parent = col.parentElement;
                const r = col.getBoundingClientRect();
                for (const sib of parent.children) {
                  if (sib === col) continue;
                  if (sib.id === 'main' || sib.querySelector('#main')) { main = sib; break; }
                  const s = sib.getBoundingClientRect();
                  if (s.width > 200 && s.height > 200 && s.left >= r.right - 4) { main = sib; break; }
                }
                if (main) break;
                col = parent;
              }
              if (!main) return;
              const parent = col.parentElement;
              col.setAttribute('data-wides-wa', 'list');
              main.setAttribute('data-wides-wa', 'main');
              parent.setAttribute('data-wides-wa', 'host');
              for (let a = parent.parentElement; a && a !== document.body; a = a.parentElement) a.setAttribute('data-wides-wa-anc', '');
              // Узкая полоса навигации (Чаты/Статусы/Каналы/Настройки) слева от списка.
              const cr = col.getBoundingClientRect();
              const scope = [...parent.children, ...(parent.parentElement ? parent.parentElement.children : [])];
              for (const el of scope) {
                if (el === col || el === main || el === parent || el.contains(col)) continue;
                const r = el.getBoundingClientRect();
                if (r.width > 0 && r.width < 100 && r.height > 300 && r.right <= cr.left + 4) el.setAttribute('data-wides-wa', 'nav');
              }
            }

            function apply() {
              const root = document.documentElement;
              if (!root) return;
              if (!state.compact) {
                root.removeAttribute('data-wides-compact');
                root.removeAttribute('data-wides-view');
                return;
              }
              addStyle();
              backButton();
              if (site === 'wa') tagWhatsApp();
              if (state.view === 'chat' && !chatOpen()) state.view = 'list';
              root.setAttribute('data-wides-compact', '');
              if (root.getAttribute('data-wides-view') !== state.view) {
                root.setAttribute('data-wides-view', state.view);
                setTimeout(() => window.dispatchEvent(new Event('resize')), 30);
              }
            }

            function setView(view) {
              state.view = view;
              apply();
            }

            function schedule() {
              if (state.queued) return;
              state.queued = true;
              requestAnimationFrame(() => {
                state.queued = false;
                try {
                  if (state.compact) {
                    if (site === 'wa') {
                      const main = document.getElementById('main');
                      if (state.main !== undefined && main && main !== state.main) state.view = 'chat';
                      state.main = main;
                    } else if (location.hash !== state.hash) {
                      state.hash = location.hash;
                      state.view = location.hash.length > 1 ? 'chat' : 'list';
                    }
                  }
                  apply();
                } catch (e) { }
              });
            }

            // Щелчок по чату в списке открывает чат на всю ширину (даже если он уже был открыт раньше).
            document.addEventListener('click', e => {
              if (!state.compact || state.view !== 'list') return;
              const t = e.target;
              if (!(t instanceof Element) || t.closest('input,textarea,[contenteditable="true"],#wides-back')) return;
              const row = site === 'tg'
                ? t.closest('#column-left .chatlist-chat, #column-left [data-peer-id]')
                : t.closest('#side [role="listitem"], #side [role="row"], #side [role="gridcell"]');
              if (!row) return;
              setTimeout(() => { if (chatOpen()) setView('chat'); }, site === 'wa' ? 250 : 120);
            }, true);

            window.addEventListener('hashchange', schedule);
            const observe = () => {
              try { new MutationObserver(schedule).observe(document.documentElement, { childList: true, subtree: true }); } catch (e) { }
              schedule();
            };
            if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', observe, { once: true });
            else observe();

            window.__wides = {
              setCompact(on) {
                state.compact = !!on;
                try { sessionStorage.setItem(KEY, on ? '1' : '0'); } catch (e) { }
                apply();
                return state.compact ? state.view : 'off';
              },
              showList() { setView('list'); },
              state() { return (state.compact ? 'on:' : 'off:') + state.view + (site === 'wa' ? ':' + !!document.querySelector('[data-wides-wa="main"]') : ''); }
            };
          } catch (e) { }
        })();
        """;
}
