#!/usr/bin/env node
const fs = require('node:fs');
const path = require('node:path');

const query = process.argv.slice(2).join(' ').trim();
if (!query) { console.error('Usage: node find-instruction.js NAME'); process.exit(1); }
const installedIndex = path.join(__dirname, '..', 'references', 'instruction-guide-index.json');
const researchIndex = path.join(__dirname, 'instruction-guide-index.json');
const indexPath = fs.existsSync(installedIndex) ? installedIndex : researchIndex;
const index = JSON.parse(fs.readFileSync(indexPath, 'utf8'));
const exact = index.sections.filter(section => section.title.toLowerCase().split(/\s+/).includes(query.toLowerCase()));
const matches = exact.length ? exact : index.sections.filter(section => section.title.toLowerCase().includes(query.toLowerCase()));
console.log(JSON.stringify({ query, manual: index.title, results: matches.slice(0, 30).map(({ title, page, path: sectionPath }) => ({ title, page, path: sectionPath })) }, null, 2));
