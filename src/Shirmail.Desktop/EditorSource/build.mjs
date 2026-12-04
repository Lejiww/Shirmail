// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
//
// Builds the editor bundle into ../editor/ (committed, so building Shirmail needs no npm). From this folder:
//   npm ci --ignore-scripts && npm run build
// Third-party licenses of the bundled packages are collected into ../editor/THIRD-PARTY-LICENSES.txt.

import { build } from 'esbuild';
import { readFileSync, writeFileSync, readdirSync, existsSync } from 'node:fs';
import { join } from 'node:path';

const out = join('..', 'editor');
const result = await build({
  entryPoints: ['src/editor.js'],
  bundle: true,
  minify: true,
  format: 'iife',
  target: ['chrome110', 'safari16'],
  outfile: join(out, 'editor.js'),
  legalComments: 'none',
  metafile: true,
  banner: { js: '/* Shirmail editor - AGPL-3.0-or-later. Bundled third-party code: see THIRD-PARTY-LICENSES.txt */' },
});

// Collect the licenses of every package that ended up in the bundle.
const packages = new Set();
for (const input of Object.keys(result.metafile.inputs)) {
  const match = input.match(/node_modules\/((?:@[^/]+\/)?[^/]+)\//);
  if (match) packages.add(match[1]);
}
let licenses = 'Third-party code bundled in editor.js\n=====================================\n\n';
for (const name of [...packages].sort()) {
  const dir = join('node_modules', ...name.split('/'));
  const pkg = JSON.parse(readFileSync(join(dir, 'package.json'), 'utf8'));
  const file = readdirSync(dir).find((f) => /^licen[cs]e/i.test(f));
  licenses += `${name} ${pkg.version} - ${pkg.license}\n`;
  licenses += file && existsSync(join(dir, file)) ? readFileSync(join(dir, file), 'utf8').trim() + '\n\n' : '(license text not shipped by the package)\n\n';
}
writeFileSync(join(out, 'THIRD-PARTY-LICENSES.txt'), licenses);
console.log(`editor.js built with ${packages.size} packages`);
