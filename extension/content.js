// Roda só nas páginas do grupo do GitLab configurado nas opções da extensão.
// Na tela de novo MR (depois de "Comparar branches e continuar"), pede a descrição à API local
// e preenche o campo. Nunca cria o MR: isso continua sendo do dev.
(() => {
  'use strict';

  const HOST_ID = 'mr-desc-helper-host';
  // Mesma regra da API: a chave do card fica no início (ex.: "ABC-123-criar-testes", "Draft: ABC-123 ...")
  const ISSUE_KEY = /^\s*(?:DRAFT:\s*)?([A-Z][A-Z0-9]+-\d+)(?![A-Z0-9])/;
  const DEFAULTS = { autoInsert: true };

  let session = 0; // incrementa a cada nova tela, para descartar respostas antigas
  let lastUrl = null;

  // ------------------------------------------------------------------ leitura da página

  function parsePage() {
    const match = location.pathname.match(/^\/(.+?)\/-\/merge_requests\/new(?:\/.*)?$/);
    if (!match) return null;

    const params = new URLSearchParams(location.search);
    const source = params.get('merge_request[source_branch]') || inputValue('merge_request[source_branch]');
    const target = params.get('merge_request[target_branch]') || inputValue('merge_request[target_branch]');
    if (!source || !target) return null; // ainda na etapa de escolher as branches

    return { projectPath: decodeURIComponent(match[1]), sourceBranch: source, targetBranch: target };
  }

  function inputValue(name) {
    const el = document.querySelector(`input[name="${name}"], select[name="${name}"]`);
    return el && el.value ? el.value : null;
  }

  function titleInput() {
    return document.querySelector('input[name="merge_request[title]"], #merge_request_title');
  }

  function anyDescriptionTextarea() {
    return document.querySelector('textarea[name="merge_request[description]"], #merge_request_description');
  }

  function visibleDescriptionTextarea() {
    const ta = anyDescriptionTextarea();
    return ta && isVisible(ta) ? ta : null;
  }

  function richEditor() {
    const editors = [...document.querySelectorAll('.ProseMirror[contenteditable="true"]')];
    return editors.find(isVisible) || null;
  }

  function plainTextToggle() {
    // "Mudar para edição de texto simples" / "Switch to plain text editing"
    return [...document.querySelectorAll('button')].find(
      (b) => isVisible(b) && /texto simples|plain text/i.test(b.textContent || '')
    ) || null;
  }

  function isVisible(el) {
    return !!(el.offsetWidth || el.offsetHeight || el.getClientRects().length);
  }

  function currentDescription() {
    const ta = visibleDescriptionTextarea();
    if (ta) return ta.value;
    const rich = richEditor();
    return rich ? editorText(rich) : null;
  }

  function editorText(el) {
    return typeof el.innerText === 'string' ? el.innerText : el.textContent || '';
  }

  function normalize(text) {
    return (text || '').replace(/\s+/g, ' ').trim();
  }

  function issueKey(text) {
    const m = (text || '').toUpperCase().match(ISSUE_KEY);
    return m ? m[1] : null;
  }

  // ------------------------------------------------------------------ preenchimento

  function setTextareaValue(textarea, value) {
    const setter = Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype, 'value').set;
    setter.call(textarea, value);
    textarea.dispatchEvent(new Event('input', { bubbles: true }));
    textarea.dispatchEvent(new Event('change', { bubbles: true }));
  }

  async function pasteIntoRichEditor(editor, text) {
    editor.focus();
    const range = document.createRange();
    range.selectNodeContents(editor);
    const selection = window.getSelection();
    selection.removeAllRanges();
    selection.addRange(range);
    await sleep(80); // o ProseMirror lê a seleção do DOM de forma assíncrona

    const data = new DataTransfer();
    data.setData('text/plain', text);
    editor.dispatchEvent(new ClipboardEvent('paste', { clipboardData: data, bubbles: true, cancelable: true }));
    await sleep(300);

    // Só conta como sucesso se o markdown virou formatação (títulos), e não texto com "##"
    return !!editor.querySelector('h2') && !editorText(editor).includes('## ');
  }

  /** Tenta preencher e devolve o método usado: textarea, plain-text, rich-paste ou null. */
  async function fillDescription(markdown) {
    const ta = visibleDescriptionTextarea();
    if (ta) {
      setTextareaValue(ta, markdown);
      return 'textarea';
    }

    // Editor rich text: o modo texto simples garante que o markdown enviado é exatamente o gerado
    const toggle = plainTextToggle();
    if (toggle) {
      toggle.click();
      const textarea = await waitFor(visibleDescriptionTextarea, 3000);
      if (textarea) {
        setTextareaValue(textarea, markdown);
        return 'plain-text';
      }
    }

    const rich = richEditor();
    if (rich && (await pasteIntoRichEditor(rich, markdown))) return 'rich-paste';

    return null;
  }

  // ------------------------------------------------------------------ painel (shadow DOM, isolado do CSS do GitLab)

  function createPanel() {
    document.getElementById(HOST_ID)?.remove();

    const host = document.createElement('div');
    host.id = HOST_ID;
    const root = host.attachShadow({ mode: 'open' });
    const dark = document.documentElement.classList.contains('gl-dark') ||
      document.body.classList.contains('gl-dark');

    root.innerHTML = `
      <style>
        :host { all: initial; }
        .panel {
          --bg: ${dark ? '#28272d' : '#ffffff'};
          --fg: ${dark ? '#ececef' : '#28272d'};
          --muted: ${dark ? '#a4a3a8' : '#626168'};
          --border: ${dark ? '#434248' : '#dcdcde'};
          --accent: ${dark ? '#7b9ef2' : '#1f75cb'};
          --warn-bg: ${dark ? '#4a3a12' : '#fdf1dd'};
          --warn-fg: ${dark ? '#f5d9a8' : '#8f4700'};
          --err-fg: ${dark ? '#fdb4a8' : '#ae1800'};
          position: fixed; right: 16px; bottom: 16px; z-index: 2147483000;
          width: min(380px, calc(100vw - 32px));
          background: var(--bg); color: var(--fg);
          border: 1px solid var(--border); border-radius: 8px;
          box-shadow: 0 8px 24px rgba(0,0,0,.25);
          font: 13px/1.45 -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, sans-serif;
        }
        header { display: flex; align-items: center; justify-content: space-between; padding: 10px 12px; border-bottom: 1px solid var(--border); }
        header strong { font-size: 13px; }
        .body { padding: 10px 12px; display: grid; gap: 8px; }
        .status { color: var(--fg); }
        .status.error { color: var(--err-fg); }
        .warn { background: var(--warn-bg); color: var(--warn-fg); border-radius: 4px; padding: 6px 8px; }
        .meta { color: var(--muted); font-size: 12px; }
        .actions { display: flex; flex-wrap: wrap; gap: 6px; }
        button {
          font: inherit; cursor: pointer; border-radius: 4px; padding: 5px 10px;
          border: 1px solid var(--border); background: transparent; color: var(--fg);
        }
        button.primary { background: var(--accent); border-color: var(--accent); color: #fff; }
        button:disabled { opacity: .5; cursor: default; }
        button.icon { border: none; padding: 2px 6px; font-size: 16px; line-height: 1; color: var(--muted); }
        details summary { cursor: pointer; color: var(--muted); }
        pre {
          white-space: pre-wrap; word-break: break-word; max-height: 220px; overflow: auto;
          margin: 6px 0 0; padding: 8px; border: 1px solid var(--border); border-radius: 4px;
          font: 12px/1.45 ui-monospace, SFMono-Regular, Consolas, monospace;
        }
        [hidden] { display: none !important; }
      </style>
      <div class="panel" role="region" aria-label="Descrição do MR com IA">
        <header>
          <strong>Descrição com IA</strong>
          <button class="icon" data-action="close" title="Fechar" aria-label="Fechar">×</button>
        </header>
        <div class="body">
          <div class="status" data-ref="status"></div>
          <div class="warn" data-ref="warnings" hidden></div>
          <div class="actions" data-ref="actions" hidden>
            <button class="primary" data-action="insert">Inserir descrição</button>
            <button data-action="copy">Copiar</button>
            <button data-action="regenerate">Gerar de novo</button>
          </div>
          <div class="actions" data-ref="setup" hidden>
            <button class="primary" data-action="options">Abrir opções</button>
            <button data-action="retry">Tentar de novo</button>
          </div>
          <details data-ref="previewBox" hidden>
            <summary>Ver texto gerado</summary>
            <pre data-ref="preview"></pre>
          </details>
          <div class="meta" data-ref="meta"></div>
        </div>
      </div>`;

    document.body.appendChild(host);
    const ref = (name) => root.querySelector(`[data-ref="${name}"]`);

    return {
      root,
      setStatus(text, isError = false) {
        const el = ref('status');
        el.textContent = text;
        el.classList.toggle('error', isError);
      },
      setWarnings(list) {
        const el = ref('warnings');
        el.hidden = list.length === 0;
        el.textContent = list.join(' ');
      },
      showActions(show) { ref('actions').hidden = !show; },
      showSetup(show) { ref('setup').hidden = !show; },
      setPreview(text) {
        ref('previewBox').hidden = !text;
        ref('preview').textContent = text || '';
      },
      setMeta(text) { ref('meta').textContent = text || ''; },
      setBusy(busy) {
        root.querySelectorAll('button:not(.icon)').forEach((b) => { b.disabled = busy; });
      },
      onAction(handler) {
        root.addEventListener('click', (event) => {
          const button = event.target.closest('button[data-action]');
          if (button) handler(button.dataset.action);
        });
      },
      remove() { host.remove(); },
    };
  }

  // ------------------------------------------------------------------ fluxo principal

  async function start() {
    const mySession = ++session;
    const page = await waitFor(parsePage, 10000);
    if (!page || mySession !== session) return;

    const settings = await chrome.storage.local.get(DEFAULTS);
    const panel = createPanel();
    let result = null;

    // Texto que o GitLab já colocou (ex.: mensagem do único commit). Se o dev não mexer, pode ser substituído.
    const initialDescription = await waitFor(() => currentDescription(), 10000) ?? '';

    const refreshWarnings = () => {
      const warnings = [];
      const branchKey = issueKey(page.sourceBranch);
      const titleKey = issueKey(titleInput()?.value);
      if (branchKey && titleKey && branchKey !== titleKey) {
        warnings.push(`O título cita ${titleKey}, mas a branch é do card ${branchKey}. Confira antes de criar.`);
      }
      if (result && Array.isArray(result.warnings)) {
        warnings.push(...result.warnings);
      }
      if (result && result.diffTruncated) {
        warnings.push('O diff era grande e foi enviado incompleto. Revise a descrição com atenção.');
      }
      panel.setWarnings(warnings);
    };
    titleInput()?.addEventListener('input', refreshWarnings);

    const descriptionUntouched = () => {
      const current = normalize(currentDescription());
      return current === '' || current === normalize(initialDescription);
    };

    const insert = async () => {
      panel.setBusy(true);
      const method = await fillDescription(result.description);
      panel.setBusy(false);

      if (method === 'textarea') {
        panel.setStatus('Descrição preenchida. Revise e crie o MR quando quiser.');
      } else if (method === 'plain-text') {
        panel.setStatus('Descrição preenchida no modo texto simples. Você pode voltar ao rich text pelo botão abaixo do editor.');
      } else if (method === 'rich-paste') {
        panel.setStatus('Descrição colada no editor. Confira a formatação antes de criar o MR.');
      } else {
        const copied = await copy(result.description);
        panel.setStatus(copied
          ? 'Não consegui preencher o campo automaticamente. O texto foi copiado: cole com Ctrl+V.'
          : 'Não consegui preencher o campo. Abra "Ver texto gerado" e copie manualmente.', true);
      }
    };

    const generate = async (regenerate) => {
      panel.showActions(false);
      panel.showSetup(false);
      panel.setBusy(true);
      panel.setStatus((regenerate ? 'Gerando uma nova descrição…' : 'Lendo as alterações e gerando a descrição…') +
        ' Em MRs grandes, pode levar alguns minutos.');

      const response = await chrome.runtime.sendMessage({
        type: 'describe',
        payload: { ...page, title: titleInput()?.value || null, regenerate },
      });
      if (mySession !== session) return; // o usuário saiu da tela

      panel.setBusy(false);
      if (!response || !response.ok) {
        panel.setStatus((response && response.error) || 'Erro desconhecido.', true);
        panel.showSetup(true);
        return;
      }

      result = response.data;
      panel.setPreview(result.description);
      panel.showActions(true);
      refreshWarnings();

      const seconds = (result.durationMs / 1000).toFixed(1);
      const cost = result.provider === 'ClaudeCode'
        ? 'assinatura'
        : `US$ ${Number(result.estimatedCostUsd).toFixed(4)}`;
      panel.setMeta(
        `${result.filesIncluded} arquivos${result.parts > 1 ? ` · ${result.parts} partes` : ''} · ` +
        `${result.inputTokens + result.outputTokens} tokens · ` +
        `${cost} · ${seconds}s${result.fromCache ? ' · cache' : ''}` +
        (result.generatorVersion ? ` · v${result.generatorVersion}` : '')
      );

      if (settings.autoInsert && descriptionUntouched()) {
        await insert();
      } else {
        panel.setStatus('Descrição pronta. A descrição atual foi editada, então nada foi substituído: use "Inserir descrição" para trocar.');
      }
    };

    panel.onAction(async (action) => {
      switch (action) {
        case 'close':
          session++;
          panel.remove();
          break;
        case 'insert':
          if (!result) return;
          if (!descriptionUntouched() && !confirm('Substituir a descrição atual pela gerada?')) return;
          await insert();
          break;
        case 'copy':
          if (result) panel.setStatus((await copy(result.description)) ? 'Texto copiado.' : 'Não consegui copiar.', false);
          break;
        case 'regenerate':
          await generate(true);
          break;
        case 'retry':
          await generate(false);
          break;
        case 'options':
          chrome.runtime.sendMessage({ type: 'openOptions' });
          break;
      }
    });

    await generate(false);
  }

  // ------------------------------------------------------------------ utilitários

  function sleep(ms) {
    return new Promise((resolve) => setTimeout(resolve, ms));
  }

  /** Repete fn até devolver algo diferente de null/undefined ou estourar o tempo. */
  async function waitFor(fn, timeoutMs) {
    const deadline = Date.now() + timeoutMs;
    while (Date.now() < deadline) {
      const value = fn();
      if (value !== null && value !== undefined) return value;
      await sleep(250);
    }
    return null;
  }

  async function copy(text) {
    try {
      await navigator.clipboard.writeText(text);
      return true;
    } catch {
      return false;
    }
  }

  // O GitLab às vezes troca de tela sem recarregar a página: observa mudanças de URL
  function checkUrl() {
    if (location.href === lastUrl) return;
    lastUrl = location.href;
    session++;
    document.getElementById(HOST_ID)?.remove();
    if (/\/-\/merge_requests\/new/.test(location.pathname)) start();
  }

  checkUrl();
  setInterval(checkUrl, 1000);
})();
