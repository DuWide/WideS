namespace DevCockpit;

/// <summary>
/// 2.2.0/2.2.1: компактный режим WhatsApp Web и Telegram Web (K) для узкого окна WideS — как на телефоне:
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
              `${P} [data-wides-wa-anc], ${P} [data-wides-wa="host"] { min-width: 0 !important; max-width: 100% !important; }`,
              `${P} [data-wides-wa="host"] { display: flex !important; grid-template-columns: none !important; overflow: hidden !important; }`,
              `${L} [data-wides-wa="main"] { display: none !important; }`,
              `${L} [data-wides-wa="list"] { flex: 1 1 auto !important; max-width: none !important; width: auto !important; min-width: 0 !important; }`,
              `${C} [data-wides-wa="list"], ${C} [data-wides-wa="nav"] { display: none !important; }`,
              `${C} [data-wides-wa="main"] { flex: 1 1 0 !important; max-width: 100% !important; width: 100% !important; min-width: 0 !important; border-inline-width: 0 !important; }`,
              // Сам чат и его шапка/лента/поле ввода — не шире видимой области.
              `${C} #main, ${C} #main > *, ${C} #main > header, ${C} #main > footer, ${C} #main footer > * { min-width: 0 !important; max-width: 100% !important; box-sizing: border-box !important; }`,
              `${C} #main { width: 100% !important; }`,
              `${C} #main header { padding-inline-start: 52px !important; }`,
              // Слои выдвижных панелей WhatsApp повторяют раскладку колонок (слот списка + слот чата) и рисуют
              // свои границы поверх чата. В узком режиме: слот скрытой колонки убираем, второй — на всю ширину.
              `${P} [data-wides-wa="layer"], ${P} [data-wides-wa-slot] { border-inline-width: 0 !important; box-shadow: none !important; }`,
              `${C} [data-wides-wa="layer"] { left: 0 !important; right: 0 !important; inset-inline: 0 !important; width: 100% !important; max-width: 100% !important;` +
                ' min-width: 0 !important; margin-inline: 0 !important; padding-inline: 0 !important; grid-template-columns: none !important; }',
              `${C} [data-wides-wa-slot="side"], ${L} [data-wides-wa-slot="main"] { display: none !important; }`,
              `${C} [data-wides-wa-slot="main"], ${L} [data-wides-wa-slot="side"] { flex: 1 1 0 !important; width: auto !important; max-width: none !important; min-width: 0 !important; margin-inline: 0 !important; }`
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

            // Слои выдвижных панелей — абсолютно позиционированные соседи колонок.
            function tagLayers() {
              const hostEl = document.querySelector('[data-wides-wa="host"]');
              if (!hostEl) return;
              for (const ch of hostEl.children) {
                const a = ch.getAttribute('data-wides-wa');
                if (a && a !== 'layer') continue;
                const pos = getComputedStyle(ch).position;
                if (pos !== 'absolute' && pos !== 'fixed') { if (a) ch.removeAttribute('data-wides-wa'); continue; }
                if (!a) ch.setAttribute('data-wides-wa', 'layer');
                if (ch.children.length < 2) continue;
                for (const k of ch.children) {
                  if (k.hasAttribute('data-wides-wa-slot')) continue;
                  const grow = parseFloat(getComputedStyle(k).flexGrow) || 0;
                  k.setAttribute('data-wides-wa-slot', grow > 0 ? 'main' : 'side');
                }
              }
            }

            // Диагностика раскладки: только размеры, позиции и CSS-свойства элементов, без текста.
            // simW > 0 — временно сузить контейнер приложения до simW px (синхронно, без отрисовки).
            function geometry(simW) {
              const out = { site, compact: state.compact, view: state.view, vw: innerWidth, vh: innerHeight, sim: simW || 0, chain: [], host: [], overflow: [], lines: [] };
              const info = (el, role) => {
                const r = el.getBoundingClientRect();
                const cs = getComputedStyle(el);
                return { role: role || '', tag: el.tagName.toLowerCase(), id: /^[a-z-]{1,24}$/i.test(el.id) ? el.id : '',
                  wa: el.getAttribute('data-wides-wa') || '', slot: el.getAttribute('data-wides-wa-slot') || '',
                  x: Math.round(r.left), w: Math.round(r.width), y: Math.round(r.top), h: Math.round(r.height),
                  pos: cs.position, disp: cs.display, width: cs.width, minW: cs.minWidth, maxW: cs.maxWidth, flex: cs.flex,
                  gtc: cs.gridTemplateColumns === 'none' ? '' : cs.gridTemplateColumns, left: cs.left, ml: cs.marginLeft, pl: cs.paddingLeft,
                  bl: cs.borderLeftStyle === 'none' ? '' : cs.borderLeftWidth, br: cs.borderRightStyle === 'none' ? '' : cs.borderRightWidth,
                  sw: el.scrollWidth, cw: el.clientWidth };
              };
              const app = site === 'wa' ? (document.getElementById('app') || document.body) : document.body;
              let restore = null;
              if (simW > 0 && app) {
                const old = app.getAttribute('style');
                app.style.setProperty('width', simW + 'px', 'important');
                app.style.setProperty('max-width', simW + 'px', 'important');
                restore = () => { if (old === null) app.removeAttribute('style'); else app.setAttribute('style', old); };
              }
              try {
                if (site === 'wa') { tagWhatsApp(); tagLayers(); }
                const main = site === 'wa' ? document.getElementById('main') : document.getElementById('column-center');
                const limit = simW > 0 ? simW : innerWidth;
                if (main) {
                  for (let el = main; el && el !== document.documentElement; el = el.parentElement) out.chain.push(info(el, 'chain'));
                  const mr = main.getBoundingClientRect();
                  const right = Math.min(mr.right, limit) + 1;
                  const seen = [];
                  for (const el of main.querySelectorAll('*')) {
                    if (out.overflow.length >= 40) break;
                    const r = el.getBoundingClientRect();
                    if (r.width <= 0 || r.height <= 0 || r.right <= right) continue;
                    if (seen.some(s => s.contains(el))) continue;
                    seen.push(el);
                    out.overflow.push(info(el, 'overflow'));
                  }
                }
                const hostEl = document.querySelector('[data-wides-wa="host"]');
                if (hostEl) for (const ch of hostEl.children) {
                  out.host.push(info(ch, 'host-child'));
                  for (const k of ch.children) if (k.getBoundingClientRect().height > 200) out.host.push(info(k, 'host-grandchild'));
                }
                for (const el of document.body.querySelectorAll('*')) {
                  if (out.lines.length >= 40) break;
                  const r = el.getBoundingClientRect();
                  if (r.height < innerHeight * 0.6 || r.width <= 0 || r.left >= limit || r.right <= 0) continue;
                  const cs = getComputedStyle(el);
                  if (cs.visibility === 'hidden') continue;
                  const b = (cs.borderLeftStyle !== 'none' && parseFloat(cs.borderLeftWidth) > 0) || (cs.borderRightStyle !== 'none' && parseFloat(cs.borderRightWidth) > 0);
                  const pseudo = ['::before', '::after'].some(p => { const c = getComputedStyle(el, p); return c.content !== 'none' && c.content !== 'normal' && parseFloat(c.height) > 100; });
                  const thin = r.width <= 4;
                  if (b || pseudo || thin) out.lines.push(Object.assign(info(el, 'line'), { pseudo, thin }));
                }
              } finally { if (restore) restore(); }
              return JSON.stringify(out);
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
              if (site === 'wa') { tagWhatsApp(); tagLayers(); }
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
              geometry(simW) { try { return geometry(+simW || 0); } catch (e) { return JSON.stringify({ error: String(e && e.name) }); } },
              state() { return (state.compact ? 'on:' : 'off:') + state.view + (site === 'wa' ? ':' + !!document.querySelector('[data-wides-wa="main"]') : ''); }
            };
          } catch (e) { }
        })();
        """;
}
