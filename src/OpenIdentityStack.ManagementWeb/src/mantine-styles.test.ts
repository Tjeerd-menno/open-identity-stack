/// <reference types="node" />
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vitest';

function walkSourceFiles(dir: string, out: string[] = []): string[] {
  for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
    const full = path.join(dir, entry.name);
    if (entry.isDirectory()) {
      if (entry.name !== 'test') walkSourceFiles(full, out);
    } else if (/\.(ts|tsx)$/.test(entry.name) && !/\.test\./.test(entry.name)) {
      out.push(full);
    }
  }
  return out;
}

describe('mantine-styles.ts completeness', () => {
  it('imports every transitive Mantine core stylesheet required by used components', () => {
    const projectRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
    const srcRoot = path.join(projectRoot, 'src');
    const coreDir = path.join(projectRoot, 'node_modules/@mantine/core');
    const notifDir = path.join(projectRoot, 'node_modules/@mantine/notifications');

    const usedComponents = new Set<string>();
    for (const file of walkSourceFiles(srcRoot)) {
      const text = fs.readFileSync(file, 'utf8');
      for (const match of text.matchAll(/import\s*\{([^}]+)\}\s*from\s*['"]@mantine\/core['"]/gs)) {
        for (const item of match[1].split(',')) {
          const clean = item.trim().replace(/^type\s+/, '').split(/\s+as\s+/)[0].trim();
          if (clean && /^[A-Z]/.test(clean) && !clean.endsWith('Props') && clean !== 'MantineColor') {
            usedComponents.add(clean);
          }
        }
      }
    }

    // Include @mantine/core components referenced by @mantine/notifications.
    const scanNotif = (dir: string) => {
      for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
        const full = path.join(dir, entry.name);
        if (entry.isDirectory()) scanNotif(full);
        else if (entry.name.endsWith('.mjs')) {
          const text = fs.readFileSync(full, 'utf8');
          for (const match of text.matchAll(/import\s*\{([^}]+)\}\s*from\s*['"]@mantine\/core['"]/gs)) {
            for (const item of match[1].split(',')) {
              const clean = item.trim().split(/\s+as\s+/)[0].trim();
              if (clean && /^[A-Z]/.test(clean)) usedComponents.add(clean);
            }
          }
        }
      }
    };
    scanNotif(path.join(notifDir, 'esm'));

    const compRoot = path.join(coreDir, 'esm/components');
    const visited = new Set<string>();
    const requiredCss = new Set<string>(['baseline.css', 'default-css-variables.css', 'global.css']);

    const walkEsm = (file: string) => {
      if (visited.has(file) || !fs.existsSync(file)) return;
      visited.add(file);
      if (file.endsWith('.css.mjs')) {
        const cssName = path.basename(file).replace(/\.module\.css\.mjs$/, '.css');
        if (fs.existsSync(path.join(coreDir, 'styles', cssName))) {
          requiredCss.add(cssName);
        }
        return;
      }
      const src = fs.readFileSync(file, 'utf8');
      const dir = path.dirname(file);
      for (const match of src.matchAll(/from\s+["'](\.[^"']+)["']/g)) {
        walkEsm(path.resolve(dir, match[1]));
      }
    };

    for (const component of usedComponents) {
      const idx = path.join(compRoot, component, 'index.mjs');
      if (fs.existsSync(idx)) walkEsm(idx);
      else walkEsm(path.join(compRoot, component, `${component}.mjs`));
    }

    const stylesFile = fs.readFileSync(path.join(srcRoot, 'mantine-styles.ts'), 'utf8');
    const imported = new Set<string>();
    for (const match of stylesFile.matchAll(/@mantine\/core\/styles\/([^'"]+\.css)/g)) {
      imported.add(match[1]);
    }

    const missing = [...requiredCss].filter((file) => !imported.has(file));
    expect(missing).toEqual([]);
  });
});
