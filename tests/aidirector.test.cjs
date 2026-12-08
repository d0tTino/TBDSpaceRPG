const http = require('http');
const { spawn } = require('child_process');
const path = require('path');
const assert = require('assert');

function startServer(relativePath, port) {
  const fullPath = path.join(__dirname, '..', relativePath);
  const env = { ...process.env, PORT: String(port) };
  return spawn('node', [fullPath], { env });
}

function request(port, options = {}) {
  return new Promise((resolve, reject) => {
    const req = http.request({ hostname: 'localhost', port, ...options }, res => {
      let data = '';
      res.on('data', c => { data += c; });
      res.on('end', () => resolve({ statusCode: res.statusCode, body: data }));
    });
    req.on('error', reject);
    if (options.method === 'POST' && options.body !== undefined) {
      if (typeof options.body === 'string') req.write(options.body);
      else req.write(JSON.stringify(options.body));
    }
    req.end();
  });
}

(async () => {
  const ports = require('../servers/ports.cjs');
  const port = ports.aidirector || 8101;
  const server = startServer('servers/aidirector/index.cjs', port);
  try {
    // Wait for server to be ready
    await new Promise(resolve => setTimeout(resolve, 100));
    const root = await request(port);
    assert.deepStrictEqual(JSON.parse(root.body), { service: 'AI Director', mode: 'read-only', endpoint: '/briefing' });
    const post = (body, endpoint = '/briefing') => request(port, {
      method: 'POST', path: endpoint, headers: { 'Content-Type': 'application/json' }, body
    });
    const brief = {
      revision: 'A'.repeat(64), second: 0,
      facts: [{ id: 'water', text: 'Water reserve is low.' }],
      encounters: [
        { id: 'routine', priority: 20, evidenceIds: ['water'] },
        { id: 'critical', priority: 100, evidenceIds: ['water'] },
        { id: 'also-critical', priority: 100, evidenceIds: ['water'] }
      ]
    };
    const ranked = await post(brief);
    assert.strictEqual(ranked.statusCode, 200);
    assert.deepStrictEqual(JSON.parse(ranked.body), {
      revision: brief.revision, rankedIds: ['also-critical', 'critical', 'routine'], mode: 'deterministic'
    });
    assert.strictEqual((await post({ action: 'test' }, '/command')).statusCode, 410);
    assert.strictEqual((await post('{')).statusCode, 400);
    assert.strictEqual((await post('')).statusCode, 400);
    assert.strictEqual((await post({ ...brief, revision: 'fake' })).statusCode, 400);
    assert.strictEqual((await post({ ...brief, encounters: [{ id: 'invented', priority: 50, evidenceIds: ['missing'] }] })).statusCode, 400);
    assert.strictEqual((await post({ ...brief, encounters: [brief.encounters[0], brief.encounters[0]] })).statusCode, 400);
    assert.strictEqual((await post({ ...brief, facts: [brief.facts[0], brief.facts[0]] })).statusCode, 400);
    assert.strictEqual((await post({ ...brief, encounters: [{ id: 'bad', priority: 101, evidenceIds: ['water'] }] })).statusCode, 400);
    const oversized = await post(' '.repeat(2 * 1024 * 1024 + 1));
    assert.strictEqual(oversized.statusCode, 413);

    console.log('AI Director tests passed');
  } finally {
    server.kill();
  }
})();

