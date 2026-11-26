// Service worker: the only part of the extension that talks to the local API.
// The token stays in the extension storage, never on the GitLab page.

const DEFAULTS = { apiUrl: 'http://127.0.0.1:5179', token: '', autoInsert: true, gitlabGroup: '', language: '' };
const SCRIPT_ID = 'mr-desc-helper';
const TIMEOUT_MS = 15 * 60 * 1000; // large MRs are analyzed in parts and can take a few minutes

// The content script is registered only for the group set in the options (nothing hardcoded in the manifest)
async function registerContentScript() {
  const { gitlabGroup } = await chrome.storage.local.get(DEFAULTS);
  const existing = await chrome.scripting.getRegisteredContentScripts({ ids: [SCRIPT_ID] });
  if (existing.length) await chrome.scripting.unregisterContentScripts({ ids: [SCRIPT_ID] });
  if (!gitlabGroup) return { ok: false, error: 'GitLab group not configured.' };

  const url = new URL(gitlabGroup);
  const granted = await chrome.permissions.contains({ origins: [`${url.origin}/*`] });
  if (!granted) return { ok: false, error: `No permission for ${url.origin}. Save the options again and accept the request.` };

  await chrome.scripting.registerContentScripts([{
    id: SCRIPT_ID,
    matches: [`${gitlabGroup.replace(/\/+$/, '')}/*`],
    js: ['content.js'],
    runAt: 'document_idle',
    persistAcrossSessions: true,
  }]);
  return { ok: true };
}

chrome.runtime.onInstalled.addListener(() => { registerContentScript().catch(() => {}); });
chrome.permissions.onRemoved.addListener(() => { registerContentScript().catch(() => {}); });

chrome.runtime.onMessage.addListener((message, sender, sendResponse) => {
  // Only accepts messages from this extension
  if (sender.id !== chrome.runtime.id) return false;

  handle(message).then(sendResponse, (error) =>
    sendResponse({ ok: false, error: String((error && error.message) || error) })
  );
  return true; // asynchronous response
});

async function handle(message) {
  const settings = await chrome.storage.local.get(DEFAULTS);

  switch (message && message.type) {
    case 'describe':
      return callApi(settings, '/api/describe', {
        method: 'POST',
        body: JSON.stringify({ ...message.payload, language: settings.language || null }),
      });
    case 'ping':
      return callApi(settings, '/api/ping', { method: 'GET' });
    case 'register':
      return registerContentScript();
    case 'openOptions':
      await chrome.runtime.openOptionsPage();
      return { ok: true };
    default:
      return { ok: false, error: 'Unknown message.' };
  }
}

async function callApi(settings, path, init) {
  if (!settings.token) {
    return { ok: false, error: 'Local token not configured. Open the extension options.', needsSetup: true };
  }

  const baseUrl = settings.apiUrl.replace(/\/+$/, '');
  let response;
  try {
    response = await fetch(baseUrl + path, {
      ...init,
      headers: { 'Content-Type': 'application/json', 'X-Helper-Token': settings.token },
      signal: AbortSignal.timeout(TIMEOUT_MS),
    });
  } catch (error) {
    if (error && error.name === 'TimeoutError') {
      return { ok: false, error: 'The local API took more than 15 minutes to respond.' };
    }
    return { ok: false, error: `Could not reach the local API at ${baseUrl}. Is it running? Use "dotnet run" in the API folder.` };
  }

  let body = null;
  try {
    body = await response.json();
  } catch {
    // response without JSON
  }

  if (!response.ok) {
    return {
      ok: false,
      error: (body && body.error) || `The local API responded with error ${response.status}.`,
      needsSetup: response.status === 401,
    };
  }
  return { ok: true, data: body };
}
