async function session() {
  const response = await fetch('/_wafish/auth/session');
  if (!response.ok) throw new Error('Session unavailable');
  return response.json();
}
async function submit(path) {
  const current = await session();
  return fetch(path, { method: 'POST', headers: { 'X-Wafish-CSRF': current.csrfToken } });
}
session().then(current => {
  document.querySelector('#visitor').textContent = current.name || 'Signed in';
  document.querySelector('#logout-provider').hidden = !current.providerLogoutEnabled;
});
fetch('/sample-capabilities').then(response => response.json()).then(capabilities => {
  document.querySelector('#send').hidden = !capabilities.supportApi;
});
document.querySelector('#send').onclick = async () => {
  try { const response = await submit('/api/support/tickets'); document.querySelector('#status').textContent = response.ok ? 'Ticket created' : `Request denied (${response.status})`; }
  catch { document.querySelector('#status').textContent = 'Service unavailable'; }
};
document.querySelector('#logout').onclick = async () => {
  const response = await submit('/_wafish/auth/logout');
  if (response.ok) location.assign('/');
};

document.querySelector('#logout-all').onclick = async () => {
  try {
    const response = await submit('/_wafish/auth/logout/all');
    if (response.ok) location.assign('/');
    else document.querySelector('#status').textContent = `Sign out denied (${response.status})`;
  } catch { document.querySelector('#status').textContent = 'Service unavailable'; }
};
document.querySelector('#logout-provider').onclick = async () => {
  try {
    const current = await session();
    const form = document.createElement('form');
    form.method = 'POST'; form.action = '/_wafish/auth/logout/provider';
    const proof = document.createElement('input');
    proof.type = 'hidden'; proof.name = 'csrfToken'; proof.value = current.csrfToken;
    form.append(proof); document.body.append(form); form.submit();
  } catch { document.querySelector('#status').textContent = 'Service unavailable'; }
};
