const http = require('http');
const { logError, parseJson } = require('../utils.cjs');
const { aidirector: defaultPort } = require('../ports.cjs');

const port = process.env.PORT || defaultPort || 8100;
const limit = 2 * 1024 * 1024;

function rankBrief(data) {
  if (!data || typeof data !== 'object' ||
      typeof data.revision !== 'string' || !/^[A-F0-9]{64}$/.test(data.revision) ||
      !Number.isSafeInteger(data.second) || data.second < 0 ||
      !Array.isArray(data.facts) || data.facts.length > 2048 ||
      !Array.isArray(data.encounters) || data.encounters.length > 2048) {
    throw new Error('Invalid briefing envelope');
  }
  const ids = new Set();
  const validId = id => typeof id === 'string' && id.length > 0 && id.length <= 512;
  for (const f of data.facts) {
    if (!f || !validId(f.id) || ids.has(f.id) ||
        typeof f.text !== 'string' || f.text.length > 16384) throw new Error('Invalid fact');
    ids.add(f.id);
  }
  const seen = new Set();
  for (const e of data.encounters) {
    if (!e || !validId(e.id) || seen.has(e.id) ||
        !Number.isInteger(e.priority) || e.priority < 0 || e.priority > 100 ||
        !Array.isArray(e.evidenceIds) || e.evidenceIds.length === 0 ||
        e.evidenceIds.some(id => !ids.has(id))) throw new Error('Invalid encounter evidence');
    seen.add(e.id);
  }
  // This service has no simulation authority. The client owns evidence,
  // commands and critical-warning order; this only returns existing IDs.
  return { revision: data.revision, rankedIds: [...data.encounters]
    .sort((a, b) => b.priority - a.priority || (a.id < b.id ? -1 : a.id > b.id ? 1 : 0))
    .map(e => e.id), mode: 'deterministic' };
}

const server = http.createServer((req, res) => {
  const json = (status, body) => {
    res.writeHead(status, { 'Content-Type': 'application/json' });
    res.end(JSON.stringify(body));
  };
  if (req.method === 'GET' && req.url === '/') {
    json(200, { service: 'AI Director', mode: 'read-only', endpoint: '/briefing' });
    return;
  }
  if (req.method === 'POST' && req.url === '/command') {
    json(410, { error: 'World commands are owned by the simulation; use /briefing for presentation.' });
    return;
  }
  if (req.method === 'POST' && req.url === '/briefing') {
    let size = 0;
    const chunks = [];
    let rejected = false;
    req.on('data', chunk => {
      if (rejected) return;
      size += chunk.length;
      if (size > limit) {
        rejected = true;
        json(413, { error: 'Briefing exceeds size limit' });
      } else chunks.push(chunk);
    });
    req.on('end', () => {
      if (rejected) return;
      const data = parseJson(Buffer.concat(chunks).toString('utf8'));
      try { json(200, rankBrief(data)); }
      catch { json(400, { error: 'Invalid briefing or evidence references' }); }
    });
    return;
  }
  json(404, { error: 'Not found' });
});

server.listen(port, () => {
  console.log(`AI Director presentation server listening on port ${port}`);
});
server.on('error', logError);
