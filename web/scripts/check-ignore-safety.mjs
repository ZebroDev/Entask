#!/usr/bin/env node
// Ignore-safety gate (2026-12-13).
//
// Background: source files have been silently excluded by ignore rules three times in one
// week — .gitignore (storage/), the public-export excludes (storage/**), and .dockerignore
// (**/storage matched Storage/ on Windows). Each time the tree still built with dotnet on the
// host, so nothing turned red until a different pipeline (export verify, docker build) ran.
//
// This gate checks every tracked C# file under src/ against all three rule sets and fails if
// any of them would exclude it:
//   1. .gitignore            via `git check-ignore --no-index` (evaluates patterns even for
//                            tracked paths; a plain `git add` of a NEW file would fail).
//   2. .dockerignore         evaluated with Docker's documented semantics (root-anchored
//                            slashless patterns, ** = any depth, last match wins) and
//                            case-insensitively, because that is the mode that failed on
//                            Windows. Stricter than Linux on purpose.
//   3. export excludes.txt   evaluated with PowerShell -like semantics (case-insensitive,
//                            * crosses separators), matching export.ps1.
//
// The matchers have built-in self-tests; if one regresses, this gate fails loudly instead of
// quietly checking nothing.

import { spawnSync } from 'node:child_process';
import { readFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url));
const repoRoot = path.resolve(here, '..', '..');
let failed = false;

function fail(message) {
  console.error(`FAIL: ${message}`);
  failed = true;
}

function escapeRegExp(ch) {
  return '\\^$.|+()[]{}'.includes(ch) ? `\\${ch}` : ch;
}

// Docker .dockerignore semantics (https://docs.docker.com/build/building/context/):
// - slashless patterns are anchored at the context root;
// - ** matches any number of directories (including zero);
// - a trailing slash is disregarded (a directory pattern covers its contents);
// - the last matching line decides, ! re-includes.
function dockerPatternToRegExp(pattern) {
  let p = pattern;
  if (p.startsWith('/')) p = p.slice(1);
  if (p.endsWith('/')) p = `${p.slice(0, -1)}/**`;
  let re = '^';
  for (let i = 0; i < p.length; i += 1) {
    const c = p[i];
    if (c === '*') {
      if (p[i + 1] === '*') {
        if (p[i + 2] === '/') {
          re += '(?:.*/)?';
          i += 2;
        } else {
          re += '.*';
          i += 1;
        }
      } else {
        re += '[^/]*';
      }
    } else if (c === '?') {
      re += '[^/]';
    } else {
      re += escapeRegExp(c);
    }
  }
  return new RegExp(`${re}$`, 'i');
}

// Docker excludes a directory by not walking into it, so a pattern that matches any ancestor
// directory also excludes the file. A later ! rule can re-include the file's own path, but it
// cannot rescue a file whose parent directory stays excluded — same shape as gitignore.
function candidatePaths(filePath) {
  const parts = filePath.split('/');
  return parts.map((_, index) => parts.slice(0, index + 1).join('/'));
}

function dockerExcluded(patterns, filePath) {
  return candidatePaths(filePath).some((candidate) => {
    let excluded = false;
    for (const raw of patterns) {
      const negated = raw.startsWith('!');
      const pattern = negated ? raw.slice(1) : raw;
      if (pattern.length === 0) continue;
      if (dockerPatternToRegExp(pattern).test(candidate)) excluded = !negated;
    }
    return excluded;
  });
}

// PowerShell -like: * crosses separators, ? is one character, comparison is case-insensitive.
function psLikeToRegExp(pattern) {
  let re = '^';
  for (const c of pattern) {
    if (c === '*') re += '.*';
    else if (c === '?') re += '.';
    else re += escapeRegExp(c);
  }
  return new RegExp(`${re}$`, 'i');
}

function psLikeMatches(patterns, filePath) {
  return patterns.some((p) => psLikeToRegExp(p).test(filePath));
}

function readPatterns(relativePath) {
  const text = readFileSync(path.join(repoRoot, relativePath), 'utf8');
  return text
    .split(/\r?\n/)
    .map((line) => line.trim())
    .filter((line) => line.length > 0 && !line.startsWith('#'));
}

function selfTest() {
  const dockerVectors = [
    ['**/storage', 'src/Entask.Api/Storage/FileSignatures.cs', true],
    ['**/storage', 'Storage/FileSignatures.cs', true],
    ['**/storage', 'src/Entask.Api/StorageX/File.cs', false],
    ['src/Entask.Api/Storage/attachments/**', 'src/Entask.Api/Storage/FileSignatures.cs', false],
    ['src/Entask.Api/Storage/attachments/**', 'src/Entask.Api/Storage/attachments/a.png', true],
    ['*.cs', 'src/Entask.Api/Storage/FileSignatures.cs', false],
    ['*.cs', 'FileSignatures.cs', true],
    ['src/Entask.Api/Storage/', 'src/Entask.Api/Storage/FileSignatures.cs', true],
    ['**/bin/**', 'src/Entask.Api/bin/Debug/x.cs', true],
  ];
  for (const [pattern, filePath, expected] of dockerVectors) {
    const actual = dockerExcluded([pattern], filePath);
    if (actual !== expected) {
      fail(`self-test: docker pattern ${pattern} on ${filePath} => ${actual}, expected ${expected}`);
    }
  }
  const exportVectors = [
    ['src/Entask.Api/Storage/**', 'src/Entask.Api/Storage/FileSignatures.cs', true],
    ['src/Entask.Api/Storage/attachments/**', 'src/Entask.Api/Storage/FileSignatures.cs', false],
    ['**/bin/**', 'src/Entask.Api/Storage/FileSignatures.cs', false],
  ];
  for (const [pattern, filePath, expected] of exportVectors) {
    const actual = psLikeMatches([pattern], filePath);
    if (actual !== expected) {
      fail(`self-test: export pattern ${pattern} on ${filePath} => ${actual}, expected ${expected}`);
    }
  }
}

function trackedSourceFiles() {
  const result = spawnSync('git', ['-C', repoRoot, 'ls-files', '-z', '--', 'src'], {
    encoding: 'utf8',
  });
  if (result.status !== 0) {
    fail(`git ls-files failed: ${result.stderr.trim()}`);
    return [];
  }
  return result.stdout
    .split('\0')
    .filter((f) => f.endsWith('.cs'))
    .sort();
}

function gitIgnored(files) {
  const result = spawnSync(
    'git',
    ['-C', repoRoot, 'check-ignore', '--no-index', '-v', '--stdin'],
    { input: `${files.join('\n')}\n`, encoding: 'utf8' },
  );
  if (result.status === 1) return [];
  if (result.status !== 0) {
    fail(`git check-ignore failed: ${result.stderr.trim()}`);
    return [];
  }
  return result.stdout
    .split(/\r?\n/)
    .filter((line) => line.length > 0)
    .map((line) => {
      const tab = line.indexOf('\t');
      return tab >= 0 ? line.slice(tab + 1) : line;
    });
}

selfTest();

const files = trackedSourceFiles();
if (files.length === 0) {
  fail('no tracked C# files under src/ — the guard would check nothing');
}

const gitHits = gitIgnored(files);
for (const hit of gitHits) fail(`.gitignore excludes ${hit}`);

const dockerPatterns = readPatterns('.dockerignore');
for (const file of files) {
  if (dockerExcluded(dockerPatterns, file)) {
    fail(`.dockerignore excludes ${file} (matched case-insensitively, the Windows behaviour)`);
  }
}

const exportPatterns = readPatterns('tools/public-export/excludes.txt');
for (const file of files) {
  if (psLikeMatches(exportPatterns, file)) {
    fail(`tools/public-export/excludes.txt excludes ${file}`);
  }
}

if (failed) {
  console.error('ignore-safety: FAIL');
  process.exit(1);
}
console.log(
  `ignore-safety: OK (${files.length} tracked C# files under src/ are included by .gitignore, .dockerignore and export excludes)`,
);
