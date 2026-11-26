// Service worker: única parte da extensão que fala com a API local.
// O token fica no armazenamento da extensão, nunca na página do GitLab.

const DEFAULTS = { apiUrl: 'http://127.0.0.1:5179', token: '', autoInsert: true, gitlabGroup: '' };
const SCRIPT_ID = 'mr-desc-helper';
const TIMEOUT_MS = 15 * 60 * 1000; // MRs grandes são analisados em partes e podem levar alguns minutos

// O content script só é registrado para o grupo configurado nas opções (nada fixo no manifest)
async function registerContentScript() {
  const { gitlabGroup } = await chrome.storage.local.get(DEFAULTS);
  const existing = await chrome.scripting.getRegisteredContentScripts({ ids: [SCRIPT_ID] });
  if (existing.length) await chrome.scripting.unregisterContentScripts({ ids: [SCRIPT_ID] });
  if (!gitlabGroup) return { ok: false, error: 'Grupo do GitLab não configurado.' };

  const url = new URL(gitlabGroup);
  const granted = await chrome.permissions.contains({ origins: [`${url.origin}/*`] });
  if (!granted) return { ok: false, error: `Sem permissão para ${url.origin}. Salve as opções de novo e aceite o pedido.` };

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
  // Só aceita mensagens da própria extensão
  if (sender.id !== chrome.runtime.id) return false;

  handle(message).then(sendResponse, (error) =>
    sendResponse({ ok: false, error: String((error && error.message) || error) })
  );
  return true; // resposta assíncrona
});

async function handle(message) {
  const settings = await chrome.storage.local.get(DEFAULTS);

  switch (message && message.type) {
    case 'describe':
      return callApi(settings, '/api/describe', { method: 'POST', body: JSON.stringify(message.payload) });
    case 'ping':
      return callApi(settings, '/api/ping', { method: 'GET' });
    case 'register':
      return registerContentScript();
    case 'openOptions':
      await chrome.runtime.openOptionsPage();
      return { ok: true };
    default:
      return { ok: false, error: 'Mensagem desconhecida.' };
  }
}

async function callApi(settings, path, init) {
  if (!settings.token) {
    return { ok: false, error: 'Token local não configurado. Abra as opções da extensão.', needsSetup: true };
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
      return { ok: false, error: 'A API local demorou mais de 15 minutos para responder.' };
    }
    return { ok: false, error: `Não consegui falar com a API local em ${baseUrl}. Ela está rodando? Use "dotnet run" na pasta da API.` };
  }

  let body = null;
  try {
    body = await response.json();
  } catch {
    // resposta sem JSON
  }

  if (!response.ok) {
    return {
      ok: false,
      error: (body && body.error) || `A API local respondeu com erro ${response.status}.`,
      needsSetup: response.status === 401,
    };
  }
  return { ok: true, data: body };
}
