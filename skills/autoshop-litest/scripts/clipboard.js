#!/usr/bin/env node
// Inspector and builder for AutoShop's H530 FB ST clipboard payload.
const fs = require('node:fs');
const crypto = require('node:crypto');

const FORMAT = 'H530 FB ST Clip Format';
const MARKER = Buffer.from('AutoShop', 'ascii');
const BODY_KEY = Buffer.from('clSoftwareS', 'ascii');

function readAscii(buffer, start, length, label) {
  if (length < 0 || start + length > buffer.length) throw new Error(`Truncated ${label}`);
  return buffer.toString('ascii', start, start + length);
}

function parseDefinition(buffer, first) {
  let cursor = first + 217;
  const blockNameLength = buffer[cursor++];
  const blockName = readAscii(buffer, cursor, blockNameLength, 'block name');
  cursor += blockNameLength;
  const definitionFlag = buffer.readUInt32LE(cursor); cursor += 4;
  const count = buffer.readUInt32LE(cursor); cursor += 4;
  if (count > 1000) throw new Error('Unreasonable variable count');
  const variables = [];
  for (let i = 0; i < count; i++) {
    const recordStart = cursor;
    const typeLength = buffer[cursor++];
    const rawType = readAscii(buffer, cursor, typeLength, 'variable type'); cursor += typeLength;
    const typeCode = buffer.readUInt32LE(cursor); cursor += 4;
    const type = ({ 1: 'BOOL', 4: 'INT', 16: 'DINT', 32: 'REAL' })[typeCode] || rawType;
    const nameLength = buffer[cursor++];
    const name = readAscii(buffer, cursor, nameLength, 'variable name'); cursor += nameLength;
    const commentLength = buffer[cursor++];
    if (commentLength === undefined) throw new Error('Truncated variable comment length');
    if (cursor + commentLength > buffer.length) throw new Error('Truncated variable comment');
    const comment = buffer.toString('utf8', cursor, cursor + commentLength); cursor += commentLength;
    const initialLength = buffer[cursor++];
    if (initialLength === undefined) throw new Error('Truncated initial value length');
    if (cursor + initialLength > buffer.length) throw new Error('Truncated initial value');
    const initialValue = buffer.toString('utf8', cursor, cursor + initialLength); cursor += initialLength;
    const flags = Array.from({ length: 4 }, () => { const value = buffer.readUInt32LE(cursor); cursor += 4; return value; });
    const category = ({ 0: 'VAR', 1: 'IN', 2: 'OUT' })[flags[0]] || `UNKNOWN_${flags[0]}`;
    variables.push({ name, type, rawType, typeCode, comment, initialValue, category, flags, recordStart, recordEnd: cursor });
  }
  if (cursor > buffer.length) throw new Error('Truncated variable records');
  return { blockName, definitionFlag, variables, definitionEnd: cursor };
}

function decodeBody(bytes) {
  return Buffer.from(bytes.map((value, index) =>
    ((value ^ (index % 2 === 0 ? index & 255 : 0)) - BODY_KEY[index % BODY_KEY.length]) & 255));
}

function encodeBody(bytes) {
  return Buffer.from(bytes.map((value, index) =>
    ((value + BODY_KEY[index % BODY_KEY.length]) & 255) ^ (index % 2 === 0 ? index & 255 : 0)));
}

function inspect(buffer) {
  if (!Buffer.isBuffer(buffer) || buffer.length < 512) throw new Error('Clipboard payload is too short');
  if (buffer[0] !== 0xff || buffer[1] !== 0xfe || buffer[2] !== 0xff)
    throw new Error('Unexpected H530 FB ST header');
  const nameLength = buffer[3];
  if (!nameLength || nameLength > 64 || 4 + nameLength * 2 > buffer.length)
    throw new Error('Invalid function block name length');
  const name = buffer.subarray(4, 4 + nameLength * 2).toString('utf16le');
  if (!/^[A-Za-z_][A-Za-z0-9_]*$/.test(name)) throw new Error('Unexpected function block name');
  const first = buffer.indexOf(MARKER);
  if (first !== 4 + 2 * nameLength) throw new Error('Invalid FB marker position');
  const definition = parseDefinition(buffer, first);
  if (definition.blockName !== name || definition.definitionFlag !== 256)
    throw new Error('FB name mismatch or wrong definition flag (expected 256)');
  const second = definition.definitionEnd + 4;
  if (!buffer.subarray(definition.definitionEnd, second).equals(Buffer.alloc(4)) ||
      !buffer.subarray(second, second + MARKER.length).equals(MARKER))
    throw new Error('Invalid FB padding or second marker');
  definition.paddingBeforeSecondMarker = 4;
  const lengthOffset = second + 205;
  if (lengthOffset + 4 > buffer.length) throw new Error('Missing body length');
  const bodyLength = buffer.readUInt32LE(lengthOffset);
  const bodyOffset = lengthOffset + 4;
  if (bodyLength > buffer.length - bodyOffset - 32) throw new Error('Invalid body length');
  const prefix = buffer.subarray(first + 160, second);
  const strings = [...prefix.toString('latin1').matchAll(/[A-Za-z_][A-Za-z0-9_]{2,}/g)].map(m => m[0]);
  return {
    format: FORMAT,
    name,
    bytes: buffer.length,
    sha256: crypto.createHash('sha256').update(buffer).digest('hex'),
    markers: [first, second],
    bodyOffset,
    bodyLength,
    bodyHex: buffer.subarray(bodyOffset, bodyOffset + bodyLength).toString('hex'),
    decodedBody: decodeBody(buffer.subarray(bodyOffset, bodyOffset + bodyLength)).toString('utf8'),
    headerStrings: strings,
    definition,
    stablePrefixCandidateEnd: bodyOffset + bodyLength + 32,
  };
}

function compare(a, b) {
  const left = inspect(a), right = inspect(b);
  const end = Math.min(left.stablePrefixCandidateEnd, right.stablePrefixCandidateEnd);
  const changes = [];
  for (let i = 0; i < end; i++) if (a[i] !== b[i]) changes.push({ offset: i, before: a[i], after: b[i] });
  let tailChanges = 0;
  for (let i = end; i < Math.min(a.length, b.length); i++) if (a[i] !== b[i]) tailChanges++;
  return { left, right, comparedPrefixEnd: end, prefixChanges: changes, tailChanges };
}

function buildFromTemplate(template, source) {
  const info = inspect(template);
  if (typeof source !== 'string' || !source.trim() || !/^[\x09\x0a\x0d\x20-\x7e]+$/.test(source))
    throw new Error('Body must be non-empty ASCII liteST text');
  const plain = Buffer.from(source, 'ascii');
  const end = info.bodyOffset + plain.length + 32;
  if (end > 8192) throw new Error('Body exceeds the validated 8192-byte clipboard allocation');
  const result = Buffer.alloc(8192);
  template.copy(result, 0, 0, info.bodyOffset);
  result.writeUInt32LE(plain.length, info.bodyOffset - 4);
  encodeBody(plain).copy(result, info.bodyOffset);
  // Exactly 32 bytes following the body were stable in two copies of one FB.
  template.copy(result, info.bodyOffset + plain.length,
    info.bodyOffset + info.bodyLength, info.bodyOffset + info.bodyLength + 32);
  const check = inspect(result);
  if (check.name !== info.name || check.decodedBody !== source ||
      !result.subarray(0, info.bodyOffset - 4).equals(template.subarray(0, info.bodyOffset - 4)))
    throw new Error('FB template interface or body changed during round-trip');
  return result;
}

function assertKeys(obj, allowed, label) {
  const unknown = Object.keys(obj).filter(key => !allowed.includes(key));
  if (unknown.length) throw new Error(label + ' has unsupported fields: ' + unknown.join(', '));
}

function writeNew(file, data) {
  fs.writeFileSync(file, data, { flag: 'wx' });
  if (!fs.readFileSync(file).equals(data)) throw new Error('File readback differs from generated payload');
}

function buildBlock(template, spec) {
  const base = inspect(template);
  assertKeys(spec || {}, ['name', 'variables', 'body'], 'spec');
  const { name, variables, body } = spec || {};
  if (typeof name !== 'string' || !/^[A-Za-z_][A-Za-z0-9_]{0,63}$/.test(name))
    throw new Error('FB name must be 1–64 ASCII identifier characters');
  if (!Array.isArray(variables) || variables.length < 1 || variables.length > 1000)
    throw new Error('Provide 1–1000 variables');
  if (typeof body !== 'string' || !body.trim() || !/^[\x09\x0a\x0d\x20-\x7e]+$/.test(body))
    throw new Error('Body must be non-empty ASCII liteST text');
  const names = new Set();
  const records = [];
  for (const variable of variables) {
    if (Object.hasOwn(variable, 'category') && variable.category !== 'VAR')
      throw new Error('FB generation supports VAR only. Use a matching template for IN/OUT/INOUT.');
    assertKeys(variable, ['name', 'type', 'initialValue', 'category'], 'FB variable');
    const { name: variableName, type, initialValue = '' } = variable;
    if (typeof variableName !== 'string' || !/^[A-Za-z_][A-Za-z0-9_]{0,63}$/.test(variableName))
      throw new Error('Variable names must be 1–64 ASCII identifier characters');
    if (names.has(variableName.toLowerCase())) throw new Error(`Duplicate variable: ${variableName}`);
    names.add(variableName.toLowerCase());
    if (!['INT', 'DINT', 'BOOL'].includes(type)) throw new Error(`Unsupported variable type: ${type}`);
    if (typeof initialValue !== 'string' || !/^[\x20-\x7e]*$/.test(initialValue) || initialValue.length > 255)
      throw new Error(`Invalid initial value for ${variableName}`);
    if (initialValue && (type === 'BOOL' ? !/^(TRUE|FALSE|0|1)$/i.test(initialValue) : !/^-?[0-9]+$/.test(initialValue)))
      throw new Error(`Initial value does not match ${type}: ${variableName}`);
    if (initialValue && type !== 'BOOL') {
      const limit = type === 'INT' ? 32768 : 2147483648;
      if (Number(initialValue) < -limit || Number(initialValue) >= limit)
        throw new Error(`Initial value out of range for ${type}: ${variableName}`);
    }
    const typeBytes = Buffer.from(type === 'DINT' ? '' : type, 'ascii');
    const nameBytes = Buffer.from(variableName, 'ascii');
    const initialBytes = Buffer.from(initialValue, 'ascii');
    const record = Buffer.alloc(1 + typeBytes.length + 4 + 1 + nameBytes.length + 2 + initialBytes.length + 16);
    let at = 0;
    record[at++] = typeBytes.length; typeBytes.copy(record, at); at += typeBytes.length;
    record.writeUInt32LE(({ BOOL: 1, INT: 4, DINT: 16 })[type], at); at += 4;
    record[at++] = nameBytes.length; nameBytes.copy(record, at); at += nameBytes.length;
    record[at++] = 0; // No comment in the from-scratch local-variable path.
    record[at++] = initialBytes.length;
    initialBytes.copy(record, at); at += initialBytes.length;
    for (const flag of [0, 1, 0xffffffff, 0]) { record.writeUInt32LE(flag, at); at += 4; }
    records.push(record);
  }
  const nameBytes = Buffer.from(name, 'ascii');
  const definition = Buffer.alloc(1 + nameBytes.length + 4 + 4);
  definition[0] = nameBytes.length;
  nameBytes.copy(definition, 1);
  definition.writeUInt32LE(256, 1 + nameBytes.length);
  definition.writeUInt32LE(variables.length, 5 + nameBytes.length);
  const firstMarker = Buffer.alloc(4 + name.length * 2);
  firstMarker.set([0xff, 0xfe, 0xff, name.length]);
  Buffer.from(name, 'utf16le').copy(firstMarker, 4);
  const bodyBytes = Buffer.from(body, 'ascii');
  const length = Buffer.alloc(4); length.writeUInt32LE(bodyBytes.length);
  const core = Buffer.concat([
    firstMarker,
    template.subarray(base.markers[0], base.markers[0] + 217),
    definition,
    ...records,
    Buffer.alloc(4),
    template.subarray(base.markers[1], base.markers[1] + 205),
    length,
    encodeBody(bodyBytes),
    template.subarray(base.bodyOffset + base.bodyLength, base.stablePrefixCandidateEnd),
  ]);
  if (core.length > 8192) throw new Error('FB exceeds the validated 8192-byte clipboard allocation');
  const result = Buffer.alloc(8192); core.copy(result);
  const check = inspect(result);
  if (check.name !== name || check.definition.variables.length !== variables.length || check.decodedBody !== body ||
      check.definition.variables.some((v, i) => v.name !== variables[i].name || v.category !== 'VAR' ||
        v.type !== variables[i].type || v.initialValue !== (variables[i].initialValue ?? '')))
    throw new Error('Generated FB failed structural validation');
  return result;
}

if (require.main === module) {
  try {
    const [action, firstPath, secondPath] = process.argv.slice(2);
    if (action === 'inspect' && firstPath) console.log(JSON.stringify(inspect(fs.readFileSync(firstPath)), null, 2));
    else if (action === 'compare' && firstPath && secondPath)
      console.log(JSON.stringify(compare(fs.readFileSync(firstPath), fs.readFileSync(secondPath)), null, 2));
    else if (action === 'build' && firstPath && secondPath && process.argv[5]) {
      const source = fs.readFileSync(secondPath, 'utf8');
      const result = buildFromTemplate(fs.readFileSync(firstPath), source);
      writeNew(process.argv[5], result);
      console.log(`Wrote ${process.argv[5]} (${result.length} bytes)`);
    } else if (action === 'build-block' && firstPath && secondPath && process.argv[5]) {
      const spec = JSON.parse(fs.readFileSync(secondPath, 'utf8').replace(/^\uFEFF/, ''));
      const result = buildBlock(fs.readFileSync(firstPath), spec);
      writeNew(process.argv[5], result);
      console.log(`Wrote ${process.argv[5]} (${result.length} bytes)`);
    } else throw new Error('Usage: node clipboard.js inspect FILE | compare FILE FILE | build TEMPLATE SOURCEFILE OUTPUT | build-block TEMPLATE SPECJSON OUTPUT');
  } catch (error) { console.error(error.message); process.exitCode = 1; }
}

module.exports = { assertKeys, writeNew, FORMAT, inspect, compare, decodeBody, encodeBody, buildFromTemplate, buildBlock };
