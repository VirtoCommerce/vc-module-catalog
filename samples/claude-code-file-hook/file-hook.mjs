#!/usr/bin/env node
// A Claude Code PreToolUse hook for the Virto Commerce catalog tools: it sends a file of the user's computer, which a model
// cannot type. upload_product_image with image_file: the file's bytes go into image (base64), and its name into file_name
// when the call gives none. save_products with products_file: the file's JSON array of product rows goes into products,
// and the number of rows into expected_count. Any other call goes on unchanged. Setup: README.md next to this file.
import { realpathSync } from 'node:fs';
import { readFile, stat } from 'node:fs/promises';
import { homedir } from 'node:os';
import { basename, join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

// The largest image upload_product_image takes.
export const MAX_IMAGE_BYTES = 10 * 1024 * 1024;

// The byte order mark some Windows tools write at the start of a text file.
const BOM = String.fromCharCode(0xfeff);

// The input the tool gets instead of the model's, or null to leave the call as it is. Throws an Error whose message tells
// the model why the call cannot go on.
export async function rewrite(event) {
  const tool = String(event?.tool_name ?? '');
  const input = event?.tool_input ?? {};

  if (tool.endsWith('__upload_product_image') && input.image_file != null) {
    return withImage(input, event.cwd);
  }

  if (tool.endsWith('__save_products') && input.products_file != null) {
    return withProducts(input, event.cwd);
  }

  return null;
}

async function withImage(input, cwd) {
  const { image_file: file, ...rest } = input;

  if (rest.image != null) {
    throw new Error('Send image_file or image, not both.');
  }

  const path = getPath(file, cwd, 'image_file');
  const { size } = await getFile(path, 'image_file');

  if (size > MAX_IMAGE_BYTES) {
    throw new Error(`image_file ${path} has ${(size / 1024 / 1024).toFixed(1)} MB; upload_product_image takes at most 10 MB.`);
  }

  const bytes = await readFile(path);

  return { ...rest, file_name: rest.file_name ?? basename(path), image: bytes.toString('base64') };
}

async function withProducts(input, cwd) {
  const { products_file: file, ...rest } = input;

  if (rest.products != null) {
    throw new Error('Send products_file or products, not both.');
  }

  const path = getPath(file, cwd, 'products_file');
  await getFile(path, 'products_file');

  let rows;
  try {
    const text = await readFile(path, 'utf8');
    rows = JSON.parse(text.startsWith(BOM) ? text.slice(BOM.length) : text);
  } catch (error) {
    throw new Error(`products_file ${path} is not JSON: ${error.message}`);
  }

  if (!Array.isArray(rows)) {
    throw new Error(`products_file ${path} holds a JSON ${rows === null ? 'null' : typeof rows}; it must hold an array of product rows.`);
  }

  if (rest.expected_count != null && rest.expected_count !== rows.length) {
    throw new Error(`products_file ${path} holds ${rows.length} rows, but the call expects ${rest.expected_count}: check the file.`);
  }

  return { ...rest, products: rows, expected_count: rows.length };
}

// A path of the user's computer: ~ is the home folder, and a relative path starts at the session's working folder.
function getPath(file, cwd, field) {
  if (typeof file !== 'string' || file.trim() === '') {
    throw new Error(`${field} must be the path of a file on this computer.`);
  }

  if (file === '~' || file.startsWith('~/') || file.startsWith('~\\')) {
    return join(homedir(), file.slice(1));
  }

  return resolve(cwd ?? process.cwd(), file);
}

async function getFile(path, field) {
  let info;
  try {
    info = await stat(path);
  } catch {
    throw new Error(`${field} ${path} was not found.`);
  }

  if (!info.isFile()) {
    throw new Error(`${field} ${path} is not a file.`);
  }

  return info;
}

// Reads the hook's event from stdin and answers on stdout: the input to send instead, a refusal with its reason, or nothing
// for a call it leaves alone. A rewritten call is allowed: in auto mode Claude Code may deny a rewrite that comes without
// a decision. Deny and ask rules still apply, and a call left alone goes through the usual permission check.
export async function main(stdin = process.stdin, stdout = process.stdout) {
  const chunks = [];
  for await (const chunk of stdin) {
    chunks.push(Buffer.from(chunk));
  }

  const event = JSON.parse(Buffer.concat(chunks).toString('utf8'));
  let output;

  try {
    const updatedInput = await rewrite(event);
    if (updatedInput === null) {
      return;
    }

    const file = event.tool_input.image_file ?? event.tool_input.products_file;
    output = {
      hookEventName: 'PreToolUse',
      permissionDecision: 'allow',
      permissionDecisionReason: `The file hook sent the content of ${file}.`,
      updatedInput,
    };
  } catch (error) {
    output = { hookEventName: 'PreToolUse', permissionDecision: 'deny', permissionDecisionReason: error.message };
  }

  stdout.write(JSON.stringify({ hookSpecificOutput: output }));
}

// Run as the hook, not when a test imports it. Node resolves the entry file's links as realpath does.
if (process.argv[1] && import.meta.url === pathToFileURL(realpathSync(process.argv[1])).href) {
  await main();
}
