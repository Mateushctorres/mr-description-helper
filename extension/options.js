const DEFAULTS = { apiUrl: 'http://127.0.0.1:5179', token: '', autoInsert: true, gitlabGroup: '', language: '' };
const $ = (id) => document.getElementById(id);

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
  const settings = await chrome.storage.local.get(DEFAULTS);
  $('gitlabGroup').value = settings.gitlabGroup;
  $('language').value = settings.language;
  $('apiUrl').value = settings.apiUrl;
  $('token').value = settings.token;
  $('autoInsert').checked = settings.autoInsert;
}

function save() {
  const group = parseGroup($('gitlabGroup').value);
  if (!group) {
    setStatus('Enter the group address with https, e.g. https://gitlab.com/my-group/.', true);
    return Promise.resolve(false);
  }
  const apiUrl = $('apiUrl').value.trim() || DEFAULTS.apiUrl;
  if (!/^http:\/\/(127\.0\.0\.1|localhost)(:\d+)?\/?$/.test(apiUrl)) {
    setStatus('Use a local address, such as http://127.0.0.1:5179.', true);
    return Promise.resolve(false);
  }

  // The permission request must come straight from the click, before any await
  return chrome.permissions.request({ origins: [group.origin] }).then(async (granted) => {
    if (!granted) {
      setStatus('Without permission for the GitLab site the extension cannot fill in the description.', true);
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
      setStatus((response && response.error) || 'Could not enable the extension on GitLab.', true);
      return false;
    }
    $('gitlabGroup').value = group.group;
    setStatus(`Saved. Active on ${group.pattern}. Reload the GitLab page.`);
    return true;
  });
}

async function test() {
  if (!(await save())) return;
  setStatus('Testing…');
  const response = await chrome.runtime.sendMessage({ type: 'ping' });
  if (response && response.ok) setStatus('Connection and token OK.');
  else setStatus((response && response.error) || 'Test failed.', true);
}

$('save').addEventListener('click', () => { save(); });
$('test').addEventListener('click', () => { test(); });
load();
