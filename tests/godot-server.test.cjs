const { spawn, spawnSync } = require('child_process');
const path = require('path');
const assert = require('assert');
const WS = require('ws');
const getFreePort = require('./helpers/port.cjs');

if (spawnSync('dotnet', ['--version']).error) {
  console.log('dotnet not found, skipping Godot server test');
  process.exit(0);
}

function waitForWS(port, timeout = 10000) {
  return new Promise((resolve, reject) => {
    const start = Date.now();
    (function attempt() {
      const ws = new WS(`ws://127.0.0.1:${port}/`);
      ws.once('open', () => {
        ws.close();
        resolve();
      });
      ws.once('error', err => {
        if (Date.now() - start > timeout) {
          reject(err);
        } else {
          setTimeout(attempt, 100);
        }
      });
    })();
  });
}

(async () => {
  const port = await getFreePort();
  const projPath = path.join(__dirname, '..', 'servers', 'godot', 'GodotServer.csproj');
  // A clean CI checkout has no Debug executable; build before launching.
  const build = spawnSync('dotnet', ['build', projPath, '--configuration', 'Debug'], {
    stdio: 'inherit'
  });
  assert.strictEqual(build.status, 0, 'Godot server build failed');
  const server = spawn('dotnet', ['run', '--project', projPath, '--configuration', 'Debug', '--no-build'], {
    env: { ...process.env, PORT: String(port) },
    stdio: ['pipe', 'inherit', 'inherit']
  });
  try {
    await waitForWS(port);
    const ws = new WS(`ws://127.0.0.1:${port}/`);
    await new Promise((resolve, reject) => {
      ws.once('open', resolve);
      ws.once('error', reject);
    });
    const item = 'MCP/Test';
    const id = '1';
    ws.send(JSON.stringify({ type: 'execute_menu_item', id, parameters: { item } }));
    const resp = await new Promise((resolve, reject) => {
      ws.once('message', data => {
        try {
          resolve(JSON.parse(data));
        } catch (e) {
          reject(e);
        }
      });
      ws.once('error', reject);
    });
    assert.deepStrictEqual(resp.result, { executed: item });
    ws.close();
    console.log('Godot server tests passed');
  } finally {
    server.stdin.end('\n');
    server.kill();
  }
})();
