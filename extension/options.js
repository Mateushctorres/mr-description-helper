const DEFAULTS = { apiUrl: 'http://127.0.0.1:5179', token: '', autoInsert: true, gitlabGroup: '' };
const $ = (id) => document.getElementById(id);

function setStatus(text, isError = false) {
  $('status').textContent = text;
  $('status').classList.toggle('error', isError);
}

// "https://gitlab.com/meu-grupo" → { origin: "https://gitlab.com/*", pattern: "https://gitlab.com/meu-grupo/*" }
function parseGroup(value) {
  let url;
  try { url = new URL(value.trim()); } catch { return null; }
  if (url.protocol !== 'https:' || url.search || url.hash) return null;
  const path = url.pathname.replace(/\/+$/, '');
  if (!path || path === '/') return null; // exige um grupo: nunca roda no GitLab inteiro
  return { group: `${url.origin}${path}/`, origin: `${url.origin}/*`, pattern: `${url.origin}${path}/*` };
}

async function load() {
  const settings = await chrome.storage.local.get(DEFAULTS);
  $('gitlabGroup').value = settings.gitlabGroup;
  $('apiUrl').value = settings.apiUrl;
  $('token').value = settings.token;
  $('autoInsert').checked = settings.autoInsert;
}

function save() {
  const group = parseGroup($('gitlabGroup').value);
  if (!group) {
    setStatus('Informe o endereço do grupo com https, ex.: https://gitlab.com/meu-grupo/.', true);
    return Promise.resolve(false);
  }
  const apiUrl = $('apiUrl').value.trim() || DEFAULTS.apiUrl;
  if (!/^http:\/\/(127\.0\.0\.1|localhost)(:\d+)?\/?$/.test(apiUrl)) {
    setStatus('Use um endereço local, como http://127.0.0.1:5179.', true);
    return Promise.resolve(false);
  }

  // O pedido de permissão precisa sair direto do clique, antes de qualquer await
  return chrome.permissions.request({ origins: [group.origin] }).then(async (granted) => {
    if (!granted) {
      setStatus('Sem a permissão para o site do GitLab a extensão não consegue preencher a descrição.', true);
      return false;
    }
    await chrome.storage.local.set({
      gitlabGroup: group.group,
      apiUrl,
      token: $('token').value.trim(),
      autoInsert: $('autoInsert').checked,
    });
    const response = await chrome.runtime.sendMessage({ type: 'register' });
    if (!response || !response.ok) {
      setStatus((response && response.error) || 'Não consegui ativar a extensão no GitLab.', true);
      return false;
    }
    $('gitlabGroup').value = group.group;
    setStatus(`Salvo. Ativa em ${group.pattern}. Recarregue a página do GitLab.`);
    return true;
  });
}

async function test() {
  if (!(await save())) return;
  setStatus('Testando…');
  const response = await chrome.runtime.sendMessage({ type: 'ping' });
  if (response && response.ok) setStatus('Conexão e token OK.');
  else setStatus((response && response.error) || 'Falha ao testar.', true);
}

$('save').addEventListener('click', () => { save(); });
$('test').addEventListener('click', () => { test(); });
load();
