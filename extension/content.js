// Runs only on the pages of the GitLab group set in the extension options.
// On the new MR screen (after "Compare branches and continue"), asks the local API for the description
// and fills in the field. It never creates the MR: that is still up to the dev.
(() => {
  'use strict';

  const HOST_ID = 'mr-desc-helper-host';
  // Same rule as the API: the issue key comes first (e.g. "ABC-123-add-tests", "Draft: ABC-123 ...")
  const ISSUE_KEY = /^\s*(?:DRAFT:\s*)?([A-Z][A-Z0-9]+-\d+)(?![A-Z0-9])/;
  const DEFAULTS = { autoInsert: true };

  let session = 0; // bumped on every new screen, to discard old responses
  let lastUrl = null;

  // ------------------------------------------------------------------ reading the page

  function parsePage() {
    const match = location.pathname.match(/^\/(.+?)\/-\/merge_requests\/new(?:\/.*)?$/);
    if (!match) return null;

    const params = new URLSearchParams(location.search);
    const source = params.get('merge_request[source_branch]') || inputValue('merge_request[source_branch]');
    const target = params.get('merge_request[target_branch]') || inputValue('merge_request[target_branch]');
    if (!source || !target) return null; // still choosing the branches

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
    // GitLab button label, in Portuguese or English: "Mudar para edição de texto simples" / "Switch to plain text editing"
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

  // ------------------------------------------------------------------ filling in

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
    await sleep(80); // ProseMirror reads the DOM selection asynchronously

    const data = new DataTransfer();
    data.setData('text/plain', text);
    editor.dispatchEvent(new ClipboardEvent('paste', { clipboardData: data, bubbles: true, cancelable: true }));
    await sleep(300);

    // Only counts as success if the markdown became formatting (headings), not text with "##"
    return !!editor.querySelector('h2') && !editorText(editor).includes('## ');
  }

  /** Tries to fill in and returns the method used: textarea, plain-text, rich-paste or null. */
  async function fillDescription(markdown) {
    const ta = visibleDescriptionTextarea();
    if (ta) {
      setTextareaValue(ta, markdown);
      return 'textarea';
    }

    // Rich text editor: plain text mode guarantees the markdown sent is exactly the generated one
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

  // ------------------------------------------------------------------ panel (shadow DOM, isolated from GitLab's CSS)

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
      <div class="panel" role="region" aria-label="AI MR description">
        <header>
          <strong>AI description</strong>
          <button class="icon" data-action="close" title="Close" aria-label="Close">×</button>
        </header>
        <div class="body">
          <div class="status" data-ref="status"></div>
          <div class="warn" data-ref="warnings" hidden></div>
          <div class="actions" data-ref="actions" hidden>
            <button class="primary" data-action="insert">Insert description</button>
            <button data-action="copy">Copy</button>
            <button data-action="regenerate">Generate again</button>
          </div>
          <div class="actions" data-ref="setup" hidden>
            <button class="primary" data-action="options">Open options</button>
            <button data-action="retry">Try again</button>
          </div>
          <details data-ref="previewBox" hidden>
            <summary>Show generated text</summary>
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

  // ------------------------------------------------------------------ main flow

  async function start() {
    const mySession = ++session;
    const page = await waitFor(parsePage, 10000);
    if (!page || mySession !== session) return;

    const settings = await chrome.storage.local.get(DEFAULTS);
    const panel = createPanel();
    let result = null;

    // Text GitLab already put there (e.g. the message of the only commit). If the dev does not touch it, it can be replaced.
    const initialDescription = await waitFor(() => currentDescription(), 10000) ?? '';

    const refreshWarnings = () => {
      const warnings = [];
      const branchKey = issueKey(page.sourceBranch);
      const titleKey = issueKey(titleInput()?.value);
      if (branchKey && titleKey && branchKey !== titleKey) {
        warnings.push(`The title mentions ${titleKey}, but the branch belongs to issue ${branchKey}. Check before creating.`);
      }
      if (result && Array.isArray(result.warnings)) {
        warnings.push(...result.warnings);
      }
      if (result && result.diffTruncated) {
        warnings.push('The diff was large and was sent incomplete. Review the description carefully.');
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
        panel.setStatus('Description filled in. Review it and create the MR when ready.');
      } else if (method === 'plain-text') {
        panel.setStatus('Description filled in plain text mode. You can switch back to rich text with the button below the editor.');
      } else if (method === 'rich-paste') {
        panel.setStatus('Description pasted into the editor. Check the formatting before creating the MR.');
      } else {
        const copied = await copy(result.description);
        panel.setStatus(copied
          ? 'Could not fill in the field automatically. The text was copied: paste it with Ctrl+V.'
          : 'Could not fill in the field. Open "Show generated text" and copy it manually.', true);
      }
    };

    const generate = async (regenerate) => {
      panel.showActions(false);
      panel.showSetup(false);
      panel.setBusy(true);
      panel.setStatus((regenerate ? 'Generating a new description…' : 'Reading the changes and generating the description…') +
        ' Large MRs can take a few minutes.');

      const response = await chrome.runtime.sendMessage({
        type: 'describe',
        payload: { ...page, title: titleInput()?.value || null, regenerate },
      });
      if (mySession !== session) return; // the user left the screen

      panel.setBusy(false);
      if (!response || !response.ok) {
        panel.setStatus((response && response.error) || 'Unknown error.', true);
        panel.showSetup(true);
        return;
      }

      result = response.data;
      panel.setPreview(result.description);
      panel.showActions(true);
      refreshWarnings();

      const seconds = (result.durationMs / 1000).toFixed(1);
      const cost = result.provider === 'ClaudeCode'
        ? 'subscription'
        : `US$ ${Number(result.estimatedCostUsd).toFixed(4)}`;
      panel.setMeta(
        `${result.filesIncluded} files${result.parts > 1 ? ` · ${result.parts} parts` : ''} · ` +
        `${result.inputTokens + result.outputTokens} tokens · ` +
        `${cost} · ${seconds}s${result.fromCache ? ' · cache' : ''}` +
        (result.language ? ` · ${result.language}` : '') +
        (result.generatorVersion ? ` · v${result.generatorVersion}` : '')
      );

      if (settings.autoInsert && descriptionUntouched()) {
        await insert();
      } else {
        panel.setStatus('Description ready. The current description was edited, so nothing was replaced: use "Insert description" to swap it.');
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
          if (!descriptionUntouched() && !confirm('Replace the current description with the generated one?')) return;
          await insert();
          break;
        case 'copy':
          if (result) panel.setStatus((await copy(result.description)) ? 'Text copied.' : 'Could not copy.', false);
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

  // ------------------------------------------------------------------ utilities

  function sleep(ms) {
    return new Promise((resolve) => setTimeout(resolve, ms));
  }

  /** Repeats fn until it returns something other than null/undefined or times out. */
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

  // GitLab sometimes switches screens without reloading the page: watch URL changes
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
