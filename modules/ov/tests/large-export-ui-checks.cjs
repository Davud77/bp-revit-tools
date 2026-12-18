const {chromium} = require('playwright');
const {PNG} = require('pngjs');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const {execFileSync} = require('node:child_process');
const {pathToFileURL} = require('node:url');

async function redDoorPixels(page) {
 const {data} = PNG.sync.read(await page.locator('#canvas-container canvas').screenshot());
 let count = 0;
 for (let i = 0; i < data.length; i += 4) {
  if (data[i] > 240 && data[i + 1] < 20 && data[i + 2] < 20) count++;
 }
 return count;
}

(async () => {
 const output = path.resolve('../../Выходные данные/Проверки ОВ/large-export');
 fs.mkdirSync(output, {recursive: true});
 const source = path.join(output, 'building.json');
 const html = path.join(output, 'heat_loss_viewer.html');
 const data = JSON.parse(fs.readFileSync(path.resolve('../../Выходные данные/Проверки ОВ/demo/building.json'), 'utf8'));
 const trianglesPerWall = 31013;
 for (const [index, room] of data.rooms.entries()) {
  room.id = index + 1;
  const [[x, y]] = room.contour;
  const z = room.baseElevation;
  // Add a dense, deterministic triangulation of a wall. Keep it out of the radiator placement candidates.
  const wall = room.surfaces[0];
  wall.exposure = 'inside';
  wall.triangles = Array.from({length: trianglesPerWall}, (_, i) => {
   const left = x + i * 5.8 / trianglesPerWall, right = x + (i + 1) * 5.8 / trianglesPerWall;
   return [left, y, z, right, y, z, left, y, z + 3];
  });
 }
 const doorRoom = data.rooms.find(room => room.levelKey === 'level-2');
 const [[doorX, doorY]] = doorRoom.contour;
 data.openings.push({
  key: 'test-door', kind: 'door', roomKeys: [doorRoom.key],
  position: [doorX + 2, doorY, doorRoom.baseElevation + 1], width: 1.2, height: 2
 });
 fs.writeFileSync(source, JSON.stringify(data));
 execFileSync('dotnet', ['run', '--project', 'tests/ExportChecks.csproj', '-c', 'Release', '--', '--render', source]);
 const jsonBytes = fs.statSync(source).size, htmlBytes = fs.statSync(html).size;
 assert.ok(jsonBytes > 40 * 1024 * 1024);
 assert.ok(htmlBytes < jsonBytes / 3);
 assert.equal(JSON.parse(fs.readFileSync(source, 'utf8')).rooms.at(-1).surfaces[0].triangles.length, trianglesPerWall);

 const browser = await chromium.launch({headless: true, channel: 'msedge'});
 try {
  const page = await browser.newPage({viewport: {width: 1440, height: 1000}});
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  await page.addInitScript(() => {
   window.radiatorJobs = [];
   const post = Worker.prototype.postMessage;
   Worker.prototype.postMessage = function(message) {
    if (message.jobs) window.radiatorJobs.push(...message.jobs.map(job => job.room.key));
    return post.call(this, message);
   };
  });
  await page.goto(pathToFileURL(html).href);
  await page.waitForFunction(() => document.getElementById('load-state').hidden, {}, {timeout: 45_000}).catch(async error => {
   throw new Error([await page.locator('#load-state').textContent(), ...errors].join('\n'), {cause: error});
  });
  assert.match(await page.locator('#legend').textContent(), /3D по контурам/);
  assert.equal(await page.locator('#room-list tr').count(), data.rooms.length);
  assert.equal(await page.locator('#show-openings').isChecked(), false);
  assert.equal(await page.locator('#show-radiators').isChecked(), false);
  assert.equal(await redDoorPixels(page), 0);
  await page.locator('#room-list tr').first().click();
  assert.deepEqual(await page.evaluate(() => window.radiatorJobs), []);
  await page.locator('#radiator-room-preview summary').click();
  await page.waitForFunction(() => document.getElementById('rad-preview-state').textContent.includes('Требуется'));
  assert.equal((await page.evaluate(() => window.radiatorJobs)).length, 1);
  assert.match(await page.locator('#rad-preview-state').textContent(), /Требуется/);
  await page.locator('#show-openings').check();
  await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
  assert.ok(await redDoorPixels(page) > 5);
  await page.locator('#show-openings').uncheck();
  assert.equal((await page.evaluate(() => window.radiatorJobs)).length, 1);
  await page.locator('#radiator-room-preview summary').click();
  await page.locator('[data-slice=single]').click();
  const sliceKeys = await page.locator('#room-list tr').evaluateAll(rows => rows.map(row => row.dataset.key));
  assert.ok(sliceKeys.length < data.rooms.length);
  await page.locator('#show-radiators').check();
  await page.locator('#radiator-progress').waitFor({state:'hidden'});
  const jobs = await page.evaluate(() => window.radiatorJobs);
  assert.deepEqual(new Set(jobs.slice(1)), new Set(sliceKeys.filter(key => key !== jobs[0])));
  await page.locator('[data-slice=all]').click();
  await page.locator('#radiator-progress').waitFor({state:'hidden'});
  assert.equal(new Set(await page.evaluate(() => window.radiatorJobs)).size, data.rooms.length);
  const download = page.waitForEvent('download');
  await page.locator('#export-results').click();
  const result = JSON.parse(fs.readFileSync(await (await download).path(), 'utf8'));
  assert.equal(result.rooms.length, data.rooms.length);
  assert.equal(result.projectName, data.projectName);
  assert.deepEqual(errors, []);
  console.log(`PASS large local export in Edge: ${jsonBytes} bytes JSON, ${htmlBytes} bytes HTML`);
 } finally {
  await browser.close();
 }
})().catch(error => { console.error(error); process.exit(1); });
