const DEFAULTS = { apiUrl: 'http://127.0.0.1:5179', token: '', autoInsert: true, gitlabGroup: '', language: '', allowLanguageChoice: true };
const $ = (id) => document.getElementById(id);
let t = (key) => key;

/** Applies the interface texts and hides the language option when the API does not allow choosing. */
async function applyTexts() {
  t = await mrhLoadTexts();
  document.documentElement.lang = t('save') === 'Salvar' ? 'pt-BR' : 'en';
  document.title = t('optionsTitle');
  document.querySelectorAll('[data-i18n]').forEach((el) => { el.textContent = t(el.dataset.i18n); });
  document.querySelectorAll('[data-i18n-placeholder]').forEach((el) => { el.placeholder = t(el.dataset.i18nPlaceholder); });
  const { allowLanguageChoice } = await chrome.storage.local.get(DEFAULTS);
  $('languageBox').hidden = allowLanguageChoice === false;
}

function setStatus(text, isError = false) {
  $('status').textContent = text;
  $('status').classList.toggle('error', isError);
}

// "https://gitlab.com/my-group" → { origin: "https://gitlab.com/*", pattern: "https://gitlab.com/my-group/*" }
function parseGroup(value) {
  let url;
  try { url = new URL(value.trim()); } catch { return null; }
  if (url.protocol !== 'https:' || url.search || url.hash) return null;
  const path = url.pathname.replace(/\/+$/, '');
  if (!path || path === '/') return null; // requires a group: never runs on the whole of GitLab
  return { group: `${url.origin}${path}/`, origin: `${url.origin}/*`, pattern: `${url.origin}${path}/*` };
}

async function load() {
  await applyTexts();
  const settings = await chrome.storage.local.get(DEFAULTS);
  $('gitlabGroup').value = settings.gitlabGroup;
  $('language').value = settings.language;
  $('apiUrl').value = settings.apiUrl;
  $('token').value = settings.token;
  $('autoInsert').checked = settings.autoInsert;

  // With a token saved, asks the API for the interface language and the language lock
  if (settings.token) {
    const response = await chrome.runtime.sendMessage({ type: 'ping' });
    if (response && response.ok) await applyTexts();
  }
}

function save() {
  const group = parseGroup($('gitlabGroup').value);
  if (!group) {
    setStatus(t('groupInvalid'), true);
    return Promise.resolve(false);
  }
  const apiUrl = $('apiUrl').value.trim() || DEFAULTS.apiUrl;
  if (!/^http:\/\/(127\.0\.0\.1|localhost)(:\d+)?\/?$/.test(apiUrl)) {
    setStatus(t('apiUrlInvalid'), true);
    return Promise.resolve(false);
  }

  // The permission request must come straight from the click, before any await
  return chrome.permissions.request({ origins: [group.origin] }).then(async (granted) => {
    if (!granted) {
      setStatus(t('permissionDenied'), true);
      return false;
    }
    await chrome.storage.local.set({
      gitlabGroup: group.group,
      language: $('language').value,
      apiUrl,
      token: $('token').value.trim(),
      autoInsert: $('autoInsert').checked,
    });
    const response = await chrome.runtime.sendMessage({ type: 'register' });
    if (!response || !response.ok) {
      setStatus((response && response.error) || t('enableFailed'), true);
      return false;
    }
    $('gitlabGroup').value = group.group;
    setStatus(t('saved', { pattern: group.pattern }));
    return true;
  });
}

async function test() {
  if (!(await save())) return;
  setStatus(t('testing'));
  const response = await chrome.runtime.sendMessage({ type: 'ping' });
  if (response && response.ok) {
    await applyTexts();
    setStatus(t('connectionOk'));
  }
  else setStatus((response && response.error) || t('testFailed'), true);
}

$('save').addEventListener('click', () => { save(); });
$('test').addEventListener('click', () => { test(); });
load();
