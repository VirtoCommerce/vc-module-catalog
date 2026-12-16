// Tests of the hook: `node --test` in this folder (Node.js 18 or later). The files live in a temporary folder, which is the
// session's working folder of the events.
import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { mkdtemp, writeFile } from 'node:fs/promises';
import { homedir, tmpdir } from 'node:os';
import { join } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';
import { MAX_IMAGE_BYTES, rewrite } from './file-hook.mjs';

const hook = fileURLToPath(new URL('./file-hook.mjs', import.meta.url));
const folder = await mkdtemp(join(tmpdir(), 'file-hook-'));
const png = Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, 1, 2, 3]);
const rows = [{ sku: 'TS-CREW', name: 'Crew Tee' }, { sku: 'TS-CREW-BLK-M', parent_sku: 'TS-CREW' }];

await writeFile(join(folder, 'tee front.png'), png);
await writeFile(join(folder, 'large.jpg'), Buffer.alloc(MAX_IMAGE_BYTES + 1));
await writeFile(join(folder, 'limit.jpg'), Buffer.alloc(MAX_IMAGE_BYTES));
// A byte order mark first, as some Windows tools write one.
await writeFile(join(folder, 'products.json'), Buffer.concat([Buffer.from([0xef, 0xbb, 0xbf]), Buffer.from(JSON.stringify(rows))]));
await writeFile(join(folder, 'object.json'), JSON.stringify(rows[0]));
await writeFile(join(folder, 'broken.json'), '[{ "sku": ');

const upload = (input) => ({ tool_name: 'mcp__virto__upload_product_image', tool_input: input, cwd: folder });
const save = (input) => ({ tool_name: 'mcp__virto__save_products', tool_input: input, cwd: folder });

test('an image file goes as its bytes, and its name as file_name', async () => {
  const input = await rewrite(upload({ store_id: 'B2B-store', sku: 'TS-1', image_file: 'tee front.png' }));

  assert.deepEqual(input, { store_id: 'B2B-store', sku: 'TS-1', file_name: 'tee front.png', image: png.toString('base64') });
});

test('the file name the call gives is kept, and an absolute path is read as it is', async () => {
  const input = await rewrite(upload({ sku: 'TS-1', file_name: 'front.png', image_file: join(folder, 'tee front.png') }));

  assert.equal(input.file_name, 'front.png');
  assert.equal(input.image, png.toString('base64'));
});

test('an image of 10 MB goes, a larger one is refused', async () => {
  const atTheLimit = await rewrite(upload({ sku: 'TS-1', image_file: 'limit.jpg' }));

  assert.equal(Buffer.from(atTheLimit.image, 'base64').length, MAX_IMAGE_BYTES);
  await assert.rejects(rewrite(upload({ sku: 'TS-1', image_file: 'large.jpg' })), /has 10\.0 MB; upload_product_image takes at most 10 MB/);
});

test('an image file and image together are refused', async () => {
  await assert.rejects(rewrite(upload({ sku: 'TS-1', image_file: 'tee front.png', image: 'AAAA' })), /Send image_file or image, not both/);
});

test('a missing file or a folder is refused with its path; ~ is the home folder', async () => {
  await assert.rejects(rewrite(upload({ sku: 'TS-1', image_file: 'missing.png' })), (error) => error.message.includes(join(folder, 'missing.png')));
  await assert.rejects(rewrite(upload({ sku: 'TS-1', image_file: '.' })), (error) => error.message === `image_file ${folder} is not a file.`);
  await assert.rejects(rewrite(upload({ sku: 'TS-1', image_file: '~/missing-file-hook.png' })),
    (error) => error.message.includes(join(homedir(), 'missing-file-hook.png')));
  await assert.rejects(rewrite(upload({ sku: 'TS-1', image_file: ' ' })), /image_file must be the path of a file/);
});

test('a JSON file of product rows goes as the rows and their count', async () => {
  const input = await rewrite(save({ store_id: 'B2B-store', products_file: 'products.json', dryRun: true }));

  assert.deepEqual(input, { store_id: 'B2B-store', dryRun: true, products: rows, expected_count: 2 });
});

test('a file that is not a JSON array of rows is refused', async () => {
  await assert.rejects(rewrite(save({ products_file: 'object.json' })), /holds a JSON object; it must hold an array of product rows/);
  await assert.rejects(rewrite(save({ products_file: 'broken.json' })), /is not JSON/);
});

test('an expected count other than the file holds is refused', async () => {
  await assert.rejects(rewrite(save({ products_file: 'products.json', expected_count: 3 })), /holds 2 rows, but the call expects 3/);
  assert.equal((await rewrite(save({ products_file: 'products.json', expected_count: 2 }))).expected_count, 2);
});

test('a products file and products together are refused', async () => {
  await assert.rejects(rewrite(save({ products_file: 'products.json', products: [] })), /Send products_file or products, not both/);
});

test('other tools, and calls without a file, are left as they are', async () => {
  assert.equal(await rewrite(upload({ sku: 'TS-1', file_name: 'a.png', image: 'AAAA' })), null);
  assert.equal(await rewrite(save({ products: rows, expected_count: 2 })), null);
  assert.equal(await rewrite({ tool_name: 'mcp__virto__upload_other_file', tool_input: { image_file: 'tee front.png' }, cwd: folder }), null);
  assert.equal(await rewrite({ tool_name: 'mcp__virto__save_prices', tool_input: { products_file: 'products.json' }, cwd: folder }), null);
});

// The hook as Claude Code runs it: the event on stdin, the answer on stdout.
function run(event) {
  return new Promise((resolve, reject) => {
    const child = spawn(process.execPath, [hook]);
    let stdout = '';
    child.stdout.on('data', (chunk) => { stdout += chunk; });
    child.on('error', reject);
    child.on('close', (code) => resolve({ code, stdout }));
    child.stdin.end(JSON.stringify(event));
  });
}

// A rewrite comes with "allow": in auto mode Claude Code may deny a rewrite without a decision, and Codex requires it.
test('as a hook: the new input allowed, a refusal with its reason, or nothing', async () => {
  const changed = await run(upload({ sku: 'TS-1', image_file: 'tee front.png' }));
  const rows = await run(save({ store_id: 'B2B-store', products_file: 'products.json' }));
  const refused = await run(upload({ sku: 'TS-1', image_file: 'missing.png' }));
  const alone = await run(upload({ sku: 'TS-1', file_name: 'a.png', image: 'AAAA' }));

  assert.equal(changed.code, 0);
  assert.deepEqual(JSON.parse(changed.stdout), {
    hookSpecificOutput: {
      hookEventName: 'PreToolUse',
      permissionDecision: 'allow',
      permissionDecisionReason: 'The file hook sent the content of tee front.png.',
      updatedInput: { sku: 'TS-1', file_name: 'tee front.png', image: png.toString('base64') },
    },
  });
  assert.equal(JSON.parse(rows.stdout).hookSpecificOutput.permissionDecisionReason, 'The file hook sent the content of products.json.');
  assert.equal(refused.code, 0);
  assert.deepEqual(JSON.parse(refused.stdout), {
    hookSpecificOutput: { hookEventName: 'PreToolUse', permissionDecision: 'deny', permissionDecisionReason: `image_file ${join(folder, 'missing.png')} was not found.` },
  });
  assert.deepEqual(alone, { code: 0, stdout: '' });
});

test('as a hook: an image of 10 MB comes out whole', async () => {
  const result = await run(upload({ sku: 'TS-1', image_file: 'limit.jpg' }));

  assert.equal(Buffer.from(JSON.parse(result.stdout).hookSpecificOutput.updatedInput.image, 'base64').length, MAX_IMAGE_BYTES);
});
