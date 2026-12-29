// DSH 桌面悬浮窗侧边栏入口：查看/打开/隐藏/退出桌面小窗。
(function () {
  'use strict';
  var CSS = `
.fw-page { height: 100%; overflow: auto; box-sizing: border-box; background: var(--dsw-alias-bg-base); color: var(--dsw-alias-label-primary); font-family: inherit; }
.fw-page * { box-sizing: border-box; }
.fw-container { width: 100%; max-width: 680px; margin: 0 auto; padding: 32px 26px 44px; }
.fw-head { display: flex; align-items: center; gap: 12px; margin-bottom: 20px; }
.fw-icon { width: 42px; height: 42px; flex: none; display: flex; align-items: center; justify-content: center; border-radius: 13px; color: var(--dsw-alias-state-business-primary, #4d6bfe); background: color-mix(in srgb, var(--dsw-alias-state-business-primary, #4d6bfe) 12%, transparent); }
.fw-title { margin: 0; font-size: 20px; line-height: 1.3; font-weight: 600; }
.fw-sub { margin: 3px 0 0; font-size: 12px; color: var(--dsw-alias-label-tertiary); }
.fw-card { border-radius: 16px; border: 0.5px solid var(--dsw-alias-border-l2); background: var(--dsw-alias-bg-layer-1, var(--dsw-alias-bg-base)); padding: 20px 22px; }
.fw-card + .fw-card { margin-top: 14px; }
.fw-status-row { display: flex; align-items: center; justify-content: space-between; gap: 12px; padding: 9px 0; font-size: 13px; }
.fw-status-row + .fw-status-row { border-top: 0.5px solid var(--dsw-alias-border-l3); }
.fw-status-label { color: var(--dsw-alias-label-secondary); }
.fw-status-value { color: var(--dsw-alias-label-primary); font-weight: 500; text-align: right; word-break: break-all; }
.fw-dot { display: inline-block; width: 8px; height: 8px; border-radius: 50%; margin-right: 7px; vertical-align: 1px; }
.fw-dot-on { background: #22c55e; }
.fw-dot-off { background: var(--dsw-alias-label-tertiary); }
.fw-dot-warn { background: #f59e0b; }
.fw-model-label { display: inline-flex; align-items: center; min-width: 0; max-width: 100%; vertical-align: bottom; }
.fw-model-label-name { min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.fw-model-label-option { justify-content: space-between; gap: 10px; width: 100%; }
.fw-model-label-meta { flex: none; margin-left: 8px; color: var(--dsw-alias-state-business-primary, #4d6bfe); font-size: 11px; font-weight: 500; line-height: 1.2; white-space: nowrap; font-variant-numeric: tabular-nums; opacity: 0.92; }
.fw-model-label-option .fw-model-label-meta { margin-left: 0; text-align: right; }
.fw-model-label-missing { color: var(--dsw-alias-label-tertiary); font-weight: 400; }
.fw-model-badge { flex: none; margin: 0 4px; padding: 0 4px; border: 1px solid currentColor; border-radius: 3px; font-size: 10px; line-height: 1.35; opacity: 0.78; white-space: nowrap; }
.fw-actions { display: flex; gap: 10px; flex-wrap: wrap; margin-top: 16px; }
.fw-btn { display: inline-flex; align-items: center; justify-content: center; gap: 6px; height: 36px; padding: 0 16px; border-radius: 10px; border: 0.5px solid var(--dsw-alias-border-l2); background: var(--dsw-alias-bg-base); color: var(--dsw-alias-label-primary); font: inherit; font-size: 13px; font-weight: 500; cursor: pointer; }
.fw-btn:hover:not(:disabled) { border-color: var(--dsw-alias-state-business-primary, #4d6bfe); color: var(--dsw-alias-state-business-primary, #4d6bfe); }
.fw-btn-primary { background: var(--dsw-alias-state-business-primary, #4d6bfe); border-color: transparent; color: #fff; }
.fw-btn-primary:hover:not(:disabled) { color: #fff; filter: brightness(1.06); }
.fw-btn:disabled { opacity: 0.55; cursor: default; }
.fw-note { margin: 14px 0 0; font-size: 12px; line-height: 1.7; color: var(--dsw-alias-label-tertiary); }
.fw-error { margin: 12px 0 0; padding: 9px 12px; border-radius: 10px; color: var(--dsw-alias-state-error-label, #ef4444); background: color-mix(in srgb, var(--dsw-alias-state-error-label, #ef4444) 10%, transparent); font-size: 12px; line-height: 1.5; }
.fw-ok { color: #16a34a; }
.fw-field { display: block; margin-top: 12px; font-size: 12px; color: var(--dsw-alias-label-secondary); }
.fw-input { display: block; width: 100%; height: 34px; margin-top: 6px; padding: 0 10px; border-radius: 9px; border: 0.5px solid var(--dsw-alias-border-l2); background: var(--dsw-alias-bg-base); color: var(--dsw-alias-label-primary); font: inherit; font-size: 12px; }
`;

  window.__ModuleLoader__.load({
    id: 'dsh-plugin-float-widget',
    factory: function (require) {
      var React = require('react');
      var h = React.createElement;
      var useState = React.useState;
      var useEffect = React.useEffect;
      var useCallback = React.useCallback;

      // 后端拒绝（401/405 等）时响应体可能不是 JSON，直接 response.json() 会只剩
      // 一句 "Unexpected token"，用户看不出原因；这里统一转成可读错误。
      function readJsonResponse(response) {
        return response.text().then(function (text) {
          var data = null;
          if (text) {
            try { data = JSON.parse(text); }
            catch (parseError) {
              throw new Error((data && data.error) || ('HTTP ' + response.status + (response.statusText ? ' ' + response.statusText : '')));
            }
          }
          if (!response.ok) throw new Error((data && data.error) || ('HTTP ' + response.status));
          if (!data) throw new Error('HTTP ' + response.status + ' 响应为空');
          return data;
        });
      }

      function FloatIcon(props) {
        var size = (props && props.size) || 22;
        return h(
          'svg',
          { width: size, height: size, viewBox: '0 0 24 24', fill: 'none', stroke: 'currentColor', strokeWidth: 1.8, strokeLinecap: 'round', strokeLinejoin: 'round', 'aria-hidden': 'true' },
          h('rect', { x: 3.5, y: 4.5, width: 17, height: 12.5, rx: 2.5 }),
          h('path', { d: 'M8 17.2 6.2 20.3 12 17.2' }),
          h('circle', { cx: 8.5, cy: 10.7, r: 1, fill: 'currentColor', stroke: 'none' }),
          h('circle', { cx: 12, cy: 10.7, r: 1, fill: 'currentColor', stroke: 'none' }),
          h('circle', { cx: 15.5, cy: 10.7, r: 1, fill: 'currentColor', stroke: 'none' })
        );
      }

      var MODEL_META_CACHE = { byId: null, pending: null };
      var modelListeners = new Set();
      function invalidateModelMeta() {
        MODEL_META_CACHE = { byId: null, pending: null };
        modelListeners.forEach(function (reload) { reload(); });
      }
      function ensureModelMeta() {
        if (MODEL_META_CACHE.byId) return Promise.resolve(MODEL_META_CACHE.byId);
        if (!MODEL_META_CACHE.pending) {
          var cache = MODEL_META_CACHE;
          cache.pending = fetch('/api/float-widget/models', { cache: 'no-store', credentials: 'same-origin' })
            .then(readJsonResponse)
            .then(function (data) {
              var byId = Object.create(null);
              byId.missingLabel = data.missing || '';
              (data.models || []).forEach(function (item) { if (item && item.id) byId[item.id] = item; });
              cache.byId = byId;
              cache.pending = null;
              return byId;
            })
            .catch(function () { cache.pending = null; return null; });
        }
        return MODEL_META_CACHE.pending;
      }

      function ModelLabel(props) {
        var model = (props && props.model) || {};
        var placement = props && props.placement;
        var name = model.name || model.id || '';
        var badgeText = '';
        if (model.badge && model.badge.text) {
          if (typeof model.badge.text === 'string') badgeText = model.badge.text;
          else if (typeof model.badge.text === 'object') badgeText = model.badge.text['zh-CN'] || model.badge.text.zh || model.badge.text.en || Object.keys(model.badge.text).map(function (key) { return model.badge.text[key]; })[0] || '';
        }
        var badge = badgeText ? h('span', { className: 'fw-model-badge' }, badgeText) : null;
        var cacheState = useState(MODEL_META_CACHE.byId);
        var byId = cacheState[0];
        var setById = cacheState[1];
        useEffect(function () {
          if (placement !== 'option') return undefined;
          var reload = function () {
            var cache = MODEL_META_CACHE;
            setById(cache.byId);
            ensureModelMeta().then(function (next) { if (modelListeners.has(reload) && cache === MODEL_META_CACHE && next) setById(next); });
          };
          modelListeners.add(reload);
          reload();
          return function () { modelListeners.delete(reload); };
        }, [placement]);
        if (placement !== 'option') {
          return h('span', { className: 'fw-model-label' }, placement === 'trigger' && badge, h('span', { className: 'fw-model-label-name' }, name), placement === 'menu' && badge);
        }
        var meta = byId && byId[model.id];
        var source = meta && meta.score && meta.score.source
          ? '评分来源：' + meta.score.source + (meta.score.date ? '（' + meta.score.date + '）' : '')
          : '';
        var label = meta ? meta.metaText : (byId && byId.missingLabel);
        var tooltip = meta
          ? [name, meta.detailText, source].filter(Boolean).join('\n')
          : [name, label].filter(Boolean).join('\n');
        return h(
          'span',
          { className: 'fw-model-label fw-model-label-option', title: tooltip },
          h('span', { className: 'fw-model-label-name' }, name),
          badge,
          label && h(
            'span',
            { className: 'fw-model-label-meta' + (meta ? '' : ' fw-model-label-missing') },
            label
          )
        );
      }

      function SourcesCard() {
        var priceState = useState('');
        var scoreState = useState('');
        var infoState = useState(null);
        var info = infoState[0];
        var errorState = useState('');
        var busyState = useState(true);
        var busy = busyState[0];

        var load = function (options) {
          busyState[1](true);
          errorState[1]('');
          fetch('/api/float-widget/sources', Object.assign({ cache: 'no-store', credentials: 'same-origin' }, options))
            .then(readJsonResponse)
            .then(function (data) {
              infoState[1](data);
              priceState[1](data.urls.price);
              scoreState[1](data.urls.score);
              invalidateModelMeta();
            })
            .catch(function (error) { errorState[1](error && error.message ? error.message : String(error)); })
            .then(function () { busyState[1](false); });
        };
        useEffect(function () { load(); }, []);

        var save = function (priceUrl, scoreUrl) {
          load({ method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ priceUrl: priceUrl, scoreUrl: scoreUrl }) });
        };
        var field = function (label, state) {
          return h('label', { className: 'fw-field' }, label,
            h('input', { className: 'fw-input', type: 'url', value: state[0], placeholder: '留空使用默认来源', onChange: function (event) { state[1](event.target.value); } }));
        };
        var statusLine = function (label, status) {
          if (!status) return null;
          return h('p', { className: status.ok ? 'fw-note fw-ok' : 'fw-error' },
            status.ok ? label + '来源读取成功：' + status.count + ' 个模型' : label + '来源读取失败：' + status.error);
        };

        return h(
          'div',
          { className: 'fw-card' },
          h('div', { className: 'fw-status-label' }, '价格与评分数据来源'),
          field('价格数据链接', priceState),
          field('评分数据链接', scoreState),
          h('div', { className: 'fw-actions' },
            h('button', { type: 'button', className: 'fw-btn fw-btn-primary', disabled: busy, onClick: function () { save(priceState[0], scoreState[0]); } }, busy ? '读取中…' : '保存并读取'),
            h('button', { type: 'button', className: 'fw-btn', disabled: busy, onClick: function () { save('', ''); } }, '恢复默认')),
          errorState[0] ? h('p', { className: 'fw-error' }, errorState[0]) : null,
          info ? statusLine('价格', info.status.price) : null,
          info ? statusLine('评分', info.status.score) : null,
      h('p', { className: 'fw-note' }, '支持 tokendealhub.com、apiprice.app、price.ailatest.org、带价格表的网页，或 JSON：{"models":[{"id":"模型ID","score":{"value":60},"price":{"input":2.8,"output":14}}]}。按模型名匹配；价格按来源的币种显示（¥ 或 $，每百万 tokens）。两个框可以填同一个链接。'),
          info ? h('p', { className: 'fw-note' }, '默认来源：' + info.defaultUrl) : null
        );
      }

      function FloatPanel() {
        var state = useState(null);
        var status = state[0];
        var setStatus = state[1];
        var errState = useState('');
        var error = errState[0];
        var setError = errState[1];
        var busyState = useState('');
        var busy = busyState[0];
        var setBusy = busyState[1];
        var msgState = useState('');
        var message = msgState[0];
        var setMessage = msgState[1];

        var refresh = useCallback(function () {
          return fetch('/api/float-widget/status', { cache: 'no-store', credentials: 'same-origin' })
            .then(readJsonResponse)
            .then(function (data) { if (!data.ok) throw new Error(data.error || '状态读取失败'); return data; })
            .then(function (data) { setStatus(data); setError(''); })
            .catch(function (error) { setError(error && error.message ? error.message : String(error)); });
        }, []);

        useEffect(function () {
          refresh();
          var timer = setInterval(refresh, 2500);
          return function () { clearInterval(timer); };
        }, [refresh]);

        var act = function (action, patch) {
          setBusy(action);
          setError('');
          setMessage('');
          fetch('/api/float-widget/action', {
            method: 'POST',
            credentials: 'same-origin',
            headers: { 'content-type': 'application/json' },
            body: JSON.stringify(Object.assign({ action: action }, patch)),
          })
            .then(readJsonResponse)
            .then(function (data) { if (data.ok === false) throw new Error(data.error || '操作失败'); return data; })
            .then(function (data) {
              if (action === 'preferences' && ('showPrice' in patch || 'showScore' in patch)) invalidateModelMeta();
              if (data.status) setStatus(data.status);
              if (data.text) setMessage(data.text);
            })
            .catch(function (error) { setError(error && error.message ? error.message : String(error)); })
            .then(function () { setBusy(''); refresh(); });
        };

        var running = !!(status && status.running);
        var pending = (status && status.pending) || 0;
        var activeTitle = status && status.activeSession ? status.activeSession.title : '';
        var activeId = status && status.activeSession ? status.activeSession.id : '';
        var resident = !!(status && status.resident);
        var prefs = status && status.preferences;
        function toggle(key, text) {
          return h('label', { className: 'fw-status-row', style: { cursor: 'pointer' } }, text,
            h('input', { type: 'checkbox', checked: !!(prefs && prefs[key]), disabled: !prefs || !!busy,
              onChange: function (e) { var patch = {}; patch[key] = e.target.checked; act('preferences', patch); } }));
        }

        return h(
          'div',
          { className: 'fw-page' },
          h(
            'div',
            { className: 'fw-container' },
            h(
              'div',
              { className: 'fw-head' },
              h('div', { className: 'fw-icon' }, h(FloatIcon, { size: 24 })),
              h(
                'div',
                null,
                h('h1', { className: 'fw-title' }, '桌面悬浮窗'),
                h('p', { className: 'fw-sub' }, '桌面对话 · 任务进展 · 可选审批与提问')
              )
            ),
            h(
              'div',
              { className: 'fw-card' },
              h(
                'div',
                { className: 'fw-status-row' },
                h('span', { className: 'fw-status-label' }, '悬浮窗状态'),
                h(
                  'span',
                  { className: 'fw-status-value' },
                  h('span', { className: 'fw-dot ' + (running ? 'fw-dot-on' : 'fw-dot-off') }),
                  running ? '运行中' : '未运行（需要时自动启动）'
                )
              ),
              h(
                'div',
                { className: 'fw-status-row' },
                h('span', { className: 'fw-status-label' }, '常驻模式'),
                h('span', { className: 'fw-status-value' }, resident ? '开启 · 关闭窗口后留在托盘' : '关闭 · 点 × 退出小窗')
              ),
              h(
                'div',
                { className: 'fw-status-row' },
                h('span', { className: 'fw-status-label' }, '待处理请求'),
                h(
                  'span',
                  { className: 'fw-status-value' },
                  pending > 0 ? h(React.Fragment, null, h('span', { className: 'fw-dot fw-dot-warn' }), pending + ' 个，等待你在小窗里确认') : '无'
                )
              ),
              h(
                'div',
                { className: 'fw-status-row' },
                h('span', { className: 'fw-status-label' }, '当前对话会话'),
                h('span', { className: 'fw-status-value' }, activeTitle ? activeTitle + (activeId ? '（' + String(activeId).slice(0, 8) + '）' : '') : '暂无活动会话')
              ),
              h(
                'div',
                { className: 'fw-actions' },
                h(
                  'button',
                  { type: 'button', className: 'fw-btn fw-btn-primary', disabled: !!busy, onClick: function () { act('show'); } },
                  busy === 'show' ? '打开中…' : '打开 / 展开悬浮窗'
                ),
                h(
                  'button',
                  { type: 'button', className: 'fw-btn', disabled: !!busy || !running, onClick: function () { act('hide'); } },
                  '隐藏到托盘'
                ),
                h(
                  'button',
                  { type: 'button', className: 'fw-btn', disabled: !!busy || !running, onClick: function () { act('quit'); } },
                  '退出悬浮窗'
                )
              ),
              error ? h('p', { className: 'fw-error' }, error) : null,
              !error && message ? h('p', { className: 'fw-note fw-ok' }, message) : null
            ),
            h('div', { className: 'fw-card' },
              h('div', { className: 'fw-status-label' }, '请求处理与模型显示'),
              toggle('takeOverRequests', '由悬浮窗接管审批和提问'),
              h('p', { className: 'fw-note' }, '默认由 DSH 处理。关闭接管会将小窗内待处理的请求交还 DSH，未提交的回答不会保留。'),
              toggle('showScore', '显示模型评分'),
              toggle('showPrice', '显示输入和输出价格'),
              h('p', { className: 'fw-note' }, '显示设置同时用于主界面模型菜单和悬浮窗，勾选后自动保存。')),
            h(SourcesCard),
            h(
              'div',
              { className: 'fw-card' },
              h('p', { className: 'fw-note', style: { marginTop: 0 } },
                '小窗默认停在屏幕右下角，可拖动；点「—」缩成一条细条，点「×」关闭窗口。开启「常驻」时关闭窗口会留在系统托盘。'
              ),
              h('p', { className: 'fw-note' },
                '开启接管后，可在小窗中处理请求，或点「在 DSH 中处理」转交。请在 DSH 中打开发起请求的会话。'
              ),
              h('p', { className: 'fw-note' },
                '平时在小窗里输入文字即可发送给当前会话；如果当前没有活动会话，请先在 DSH 里打开一个会话。'
              )
            )
          )
        );
      }

      return {
        inject: ['slots'],
        apply: function (ctx) {
          var style = document.createElement('style');
          style.setAttribute('data-dsh-plugin', 'dsh-plugin-float-widget');
          style.textContent = CSS;
          document.head.appendChild(style);
          ctx.effect(function () {
            return function () {
              if (style.parentNode) style.parentNode.removeChild(style);
            };
          });
          ctx.slots.inject('main', function () {
            return ctx.slots.register({ name: 'main', key: 'float-widget' }, FloatPanel);
          });
          ctx.slots.inject('sidebar.panellist', function () {
            return ctx.slots.register(
              { name: 'sidebar.panellist', id: 'float-widget', order: 31, label: '悬浮窗' },
              FloatIcon
            );
          });
          ctx.slots.inject('conversation.input.model.label', function () {
            return ctx.slots.register({ name: 'conversation.input.model.label' }, ModelLabel);
          });
        },
      };
    },
  });
})();
