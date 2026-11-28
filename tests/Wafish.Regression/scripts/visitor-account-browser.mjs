import { createRequire } from 'node:module';
import { resolve } from 'node:path';
const require = createRequire(resolve('src/Wafish.ReactUi/ClientApp/package.json'));
const { chromium, expect } = require('@playwright/test');
const AxeBuilder = require('@axe-core/playwright').default;
const upstream = process.argv[2];
if (!/^http:\/\/127\.0\.0\.1:\d+\/?$/.test(upstream)) throw new Error('An owned loopback fixture is required.');
// Real HTTPS redirects pass through a task-owned proxy. No external hosts are reachable.
const { mkdtempSync, readFileSync, rmSync } = await import('node:fs');
const { tmpdir } = await import('node:os');
const { execFileSync } = await import('node:child_process');
const https = await import('node:https');
const http = await import('node:http');
const net = await import('node:net');
const directory = mkdtempSync(resolve(tmpdir(), 'wafish-account-tls-'));
execFileSync('openssl', ['req', '-x509', '-newkey', 'rsa:2048', '-nodes', '-days', '1',
  '-subj', '/CN=site.test', '-keyout', resolve(directory, 'key.pem'), '-out', resolve(directory, 'cert.pem')], { stdio: 'ignore' });
const server = https.createServer({ key: readFileSync(resolve(directory, 'key.pem')), cert: readFileSync(resolve(directory, 'cert.pem')) }, (request, response) => {
  if (request.headers.host === 'provider.test') {
    const url = new URL(request.url, 'https://provider.test');
    const callback = new URL(url.searchParams.get('redirect_uri'));
    if (callback.origin !== 'https://site.test') { response.writeHead(400).end(); return; }
    callback.searchParams.set('code', url.searchParams.get('code_challenge'));
    callback.searchParams.set('state', url.searchParams.get('state'));
    response.writeHead(302, { location: callback.href }).end(); return;
  }
  if (request.headers.host !== 'site.test') { response.writeHead(403).end(); return; }
  if (request.url === '/favicon.ico') { response.writeHead(204).end(); return; }
  const forwarded = http.request(new URL(request.url, upstream), { method: request.method,
    headers: { ...request.headers, 'x-forwarded-proto': 'https' } }, result => {
    response.writeHead(result.statusCode, result.headers); result.pipe(response);
  });
  forwarded.on('error', () => response.writeHead(502).end()); request.pipe(forwarded);
});
const proxy = http.createServer((_, response) => response.writeHead(403).end());
proxy.on('connect', (request, client, head) => {
  if (!['site.test:443', 'provider.test:443'].includes(request.url)) { client.destroy(); return; }
  const target = net.connect(server.address().port, '127.0.0.1', () => {
    client.write('HTTP/1.1 200 Connection Established\r\n\r\n'); target.write(head); client.pipe(target); target.pipe(client);
  });
  client.on('error', () => target.destroy()); target.on('error', () => client.destroy());
});
await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
await new Promise(resolve => proxy.listen(0, '127.0.0.1', resolve));
let browser;
try {
  browser = await chromium.launch({ headless: true, executablePath: process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE,
    proxy: { server: `http://127.0.0.1:${proxy.address().port}` } });
  const context = await browser.newContext({ ignoreHTTPSErrors: true });
  const page = await context.newPage();
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  page.on('console', message => { if (message.type() === 'error') errors.push(message.text()); });
  await page.goto('https://site.test/_wafish/auth/login/github?returnUrl=%2F_wafish%2Fauth%2Faccount');
  await expect(page.getByRole('heading', { name: 'Your account', exact: true })).toBeVisible();
  const form = page.locator('form').filter({ has: page.getByRole('button', { name: 'Link github-two', exact: true }) });
  await form.getByRole('checkbox').check();
  await form.getByRole('button').click();
  await expect(page.getByRole('heading', { name: 'Sign in', exact: true })).toBeVisible();
  await page.getByRole('link', { name: 'github-two', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Your account', exact: true })).toBeVisible();
  const unlink = page.locator('form').filter({ has: page.getByRole('button', { name: 'Unlink github', exact: true }) });
  await unlink.getByRole('checkbox').check();
  await unlink.getByRole('button').click();
  await expect(page.getByRole('heading', { name: 'Sign in', exact: true })).toBeVisible();
  await page.getByRole('link', { name: 'github-two', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Your account', exact: true })).toBeVisible();
  await expect(page.getByRole('button', { name: /^Unlink/ })).toHaveCount(0);
  const accessibility = await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa', 'wcag21aa']).analyze();
  if (accessibility.violations.length) throw new Error(JSON.stringify(accessibility.violations.map(v => ({ id: v.id, impact: v.impact }))));
  if (errors.length) throw new Error(errors.join('\n'));
  console.log('PASS: account consent, HTTPS redirects, secure cookies, unlink, and accessibility');
} finally {
  await browser?.close(); server.closeAllConnections(); server.close(); proxy.closeAllConnections(); proxy.close();
  rmSync(directory, { recursive: true, force: true });
}
