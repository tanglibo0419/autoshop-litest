#!/usr/bin/env node
// Inspector and template builder for AutoShop's H530 FC ST clipboard payload.
const fs = require('node:fs');
const crypto = require('node:crypto');
const { decodeBody, encodeBody, assertKeys, writeNew } = require('./clipboard.js');

const FORMAT = 'H530 FC ST Clip Format';
const MARKER = Buffer.from('AutoShop', 'ascii');
const TYPE_CODES = { 4: 'INT' }; // Only INT has been observed in an FC sample.
const CATEGORIES = { 0: 'VAR', 1: 'IN', 2: 'OUT' };

function inspect(buffer) {
  if (!Buffer.isBuffer(buffer) || buffer.length < 512) throw new Error('FC payload is too short');
  if (!buffer.subarray(0, 3).equals(Buffer.from([0xff, 0xfe, 0xff])))
    throw new Error('Unexpected FC clipboard header');
  const nameLength = buffer[3];
  if (!nameLength || nameLength > 64 || 4 + 2 * nameLength > buffer.length)
    throw new Error('Invalid FC name length');
  const name = buffer.subarray(4, 4 + 2 * nameLength).toString('utf16le');
  if (!/^[A-Za-z_][A-Za-z0-9_]*$/.test(name)) throw new Error('Unexpected FC name');
  const first = buffer.indexOf(MARKER);
  if (first !== 4 + 2 * nameLength)
    throw new Error('Unexpected FC marker positions');
  let at = first + 217;
  const blockNameLength = buffer[at++];
  const blockName = buffer.toString('ascii', at, at + blockNameLength); at += blockNameLength;
  if (blockName !== name) throw new Error('FC header and definition names differ');
  const definitionFlag = buffer.readUInt32LE(at); at += 4;
  if (definitionFlag !== 512) throw new Error(`Unexpected FC definition flag ${definitionFlag}`);
  const count = buffer.readUInt32LE(at); at += 4;
  if (count > 1000) throw new Error('Unreasonable FC variable count');
  const variables = [];
  for (let i = 0; i < count; i++) {
    const recordStart = at;
    const typeTextLength = buffer[at++];
    if (at + typeTextLength + 4 >= buffer.length) throw new Error('Truncated FC type');
    const rawType = buffer.toString('ascii', at, at + typeTextLength); at += typeTextLength;
    const typeCode = buffer.readUInt32LE(at); at += 4;
    const variableNameLength = buffer[at++];
    if (!variableNameLength || at + variableNameLength >= buffer.length) throw new Error('Truncated FC variable name');
    const variableName = buffer.toString('ascii', at, at + variableNameLength); at += variableNameLength;
    const commentLength = buffer[at++];
    if (at + commentLength + 12 > buffer.length) throw new Error('Truncated FC variable comment');
    const comment = buffer.toString('utf8', at, at + commentLength); at += commentLength;
    const flags = [buffer.readUInt32LE(at), buffer.readUInt32LE(at + 4), buffer.readUInt32LE(at + 8)];
    at += 12;
    variables.push({ name: variableName, type: TYPE_CODES[typeCode] || rawType || `CODE_${typeCode}`,
      rawType, typeCode, comment, category: CATEGORIES[flags[0]] || `UNKNOWN_${flags[0]}`,
      flags, recordStart, recordEnd: at });
  }
  const second = at + 4;
  if (!buffer.subarray(at, second).equals(Buffer.alloc(4)) ||
      !buffer.subarray(second, second + MARKER.length).equals(MARKER))
    throw new Error('Invalid FC padding or second marker');
  const bodyLengthOffset = second + 205;
  const bodyLength = buffer.readUInt32LE(bodyLengthOffset);
  const bodyOffset = bodyLengthOffset + 4;
  if (bodyOffset + bodyLength + 32 > buffer.length) throw new Error('Truncated FC body or suffix');
  const body = decodeBody(buffer.subarray(bodyOffset, bodyOffset + bodyLength));
  return { format: FORMAT, name, bytes: buffer.length,
    sha256: crypto.createHash('sha256').update(buffer).digest('hex'),
    markers: [first, second], definitionFlag, variables,
    bodyOffset, bodyLength, decodedBody: body.toString('utf8'),
    bodyBytesRoundTrip: Buffer.from(body.toString('utf8'), 'utf8').equals(body) };
}

function buildFromTemplate(template, source, newName = undefined) {
  const info = inspect(template);
  const name = newName === undefined ? info.name : newName;
  if (!/^[A-Za-z_][A-Za-z0-9_]*$/.test(name) || name.length !== info.name.length)
    throw new Error('FC name must be ASCII and match the template name length');
  if (typeof source !== 'string' || !source.trim() || !/^[\x09\x0a\x0d\x20-\x7e]+$/.test(source))
    throw new Error('FC source must be non-empty ASCII liteST');
  const sourceBytes = Buffer.from(source, 'ascii');
  if (info.bodyOffset + sourceBytes.length + 32 > template.length)
    throw new Error('FC source exceeds the captured allocation');
  const result = Buffer.alloc(template.length);
  template.copy(result, 0, 0, info.bodyOffset);
  Buffer.from(name, 'utf16le').copy(result, 4);
  Buffer.from(name, 'ascii').copy(result, info.markers[0] + 218);
  result.writeUInt32LE(sourceBytes.length, info.bodyOffset - 4);
  encodeBody(sourceBytes).copy(result, info.bodyOffset);
  template.copy(result, info.bodyOffset + sourceBytes.length,
    info.bodyOffset + info.bodyLength, info.bodyOffset + info.bodyLength + 32);
  const check = inspect(result);
  if (check.name !== name || check.variables.length !== info.variables.length || check.decodedBody !== source ||
      !result.subarray(info.markers[0] + 218 + name.length, info.bodyOffset - 4)
        .equals(template.subarray(info.markers[0] + 218 + name.length, info.bodyOffset - 4)))
    throw new Error('Generated FC failed structural round-trip');
  return result;
}

function buildBlock(template, spec) {
  const base = inspect(template);
  assertKeys(spec || {}, ['name', 'variables', 'body'], 'spec');
  const { name, variables, body } = spec || {};
  if (typeof name !== 'string' || !/^[A-Za-z_][A-Za-z0-9_]{0,63}$/.test(name))
    throw new Error('FC name must be a 1–64 character ASCII identifier');
  if (!Array.isArray(variables) || variables.length < 1 || variables.length > 1000)
    throw new Error('FC spec requires 1–1000 variables');
  if (typeof body !== 'string' || !body.trim() || !/^[\x09\x0a\x0d\x20-\x7e]+$/.test(body))
    throw new Error('FC body must be non-empty ASCII liteST');
  const names = new Set();
  const records = [];
  for (const variable of variables) {
    const { name: variableName, type, category } = variable;
    if (typeof variableName !== 'string' || !/^[A-Za-z_][A-Za-z0-9_]{0,63}$/.test(variableName))
      throw new Error('FC variable name must be a 1–64 character ASCII identifier');
    if (names.has(variableName.toLowerCase())) throw new Error(`Duplicate FC variable ${variableName}`);
    names.add(variableName.toLowerCase());
    if (type !== 'INT') throw new Error(`Unverified FC type: ${type}; from-scratch generation supports INT only`);
    if (!['IN', 'OUT', 'VAR'].includes(category)) throw new Error(`Unverified FC category: ${category}`);
    if (Object.hasOwn(variable, 'initialValue')) throw new Error('FC variables cannot specify initial values');
    if (Object.hasOwn(variable, 'comment')) throw new Error('FC variable comments are not validated for generation');
    assertKeys(variable, ['name', 'type', 'category'], 'FC variable');
    const nameBytes = Buffer.from(variableName, 'ascii');
    const record = Buffer.alloc(1 + 4 + 1 + nameBytes.length + 1 + 12);
    let at = 0;
    record[at++] = 0; // Native INT FC sample has empty type text.
    record.writeUInt32LE(4, at); at += 4;
    record[at++] = nameBytes.length;
    nameBytes.copy(record, at); at += nameBytes.length;
    record[at++] = 0; // Empty comment.
    for (const flag of [({ VAR: 0, IN: 1, OUT: 2 })[category], 0xffffffff, 0]) {
      record.writeUInt32LE(flag, at); at += 4;
    }
    records.push(record);
  }
  const blockName = Buffer.from(name, 'ascii');
  const definition = Buffer.alloc(1 + blockName.length + 8);
  definition[0] = blockName.length;
  blockName.copy(definition, 1);
  definition.writeUInt32LE(512, 1 + blockName.length);
  definition.writeUInt32LE(variables.length, 5 + blockName.length);
  const firstMarker = Buffer.alloc(4 + name.length * 2);
  firstMarker.set([0xff, 0xfe, 0xff, name.length]);
  Buffer.from(name, 'utf16le').copy(firstMarker, 4);
  const source = Buffer.from(body, 'ascii');
  const sourceLength = Buffer.alloc(4);
  sourceLength.writeUInt32LE(source.length);
  const core = Buffer.concat([
    firstMarker,
    template.subarray(base.markers[0], base.markers[0] + 217),
    definition, ...records, Buffer.alloc(4),
    template.subarray(base.markers[1], base.markers[1] + 205),
    sourceLength, encodeBody(source),
    template.subarray(base.bodyOffset + base.bodyLength, base.bodyOffset + base.bodyLength + 32),
  ]);
  if (core.length > template.length) throw new Error('FC exceeds captured clipboard allocation');
  const result = Buffer.alloc(template.length);
  core.copy(result);
  const check = inspect(result);
  if (check.name !== name || check.decodedBody !== body || check.variables.length !== variables.length
      || check.variables.some((v, i) => v.name !== variables[i].name || v.category !== variables[i].category || v.type !== 'INT'))
    throw new Error('Generated FC failed structural verification');
  return result;
}

if (require.main === module) {
  try {
    const [action, first, second, third, fourth] = process.argv.slice(2);
    if (action === 'inspect' && first) console.log(JSON.stringify(inspect(fs.readFileSync(first)), null, 2));
    else if (action === 'build' && first && second && third) {
      const output = buildFromTemplate(fs.readFileSync(first), fs.readFileSync(second, 'utf8'), fourth);
      writeNew(third, output);
      console.log(`Wrote experimental FC payload ${third} (${output.length} bytes)`);
    } else if (action === 'build-block' && first && second && third) {
      const output = buildBlock(fs.readFileSync(first), JSON.parse(fs.readFileSync(second, 'utf8').replace(/^\uFEFF/, '')));
      writeNew(third, output);
      console.log(`Wrote experimental FC payload ${third} (${output.length} bytes)`);
    } else throw new Error('Usage: fc-clipboard.js inspect FILE | build TEMPLATE SOURCE OUTPUT [NEW_NAME_SAME_LENGTH] | build-block TEMPLATE SPECJSON OUTPUT');
  } catch (error) { console.error(error.message); process.exitCode = 1; }
}

module.exports = { FORMAT, inspect, buildFromTemplate, buildBlock };
