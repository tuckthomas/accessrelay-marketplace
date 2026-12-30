import { describe, expect, it } from 'vitest';
import { execFileSync } from 'node:child_process';
import { readFileSync, readdirSync } from 'node:fs';
import { join, resolve } from 'node:path';

const uiDir = resolve('ui');

describe('NBA 2K27 Quick Stop plugin UI guardrails', () => {
  const tsxFiles = readdirSync(uiDir).filter(name => name.endsWith('.tsx'));

  it('uses Studio shared primitives with no raw controls, unstyled buttons, or clickable div/span', () => {
    for (const name of tsxFiles) {
      const code = readFileSync(join(uiDir, name), 'utf8');
      expect(code, `${name}: raw form/button/details element`).not.toMatch(/<(?:input|select|textarea|button|details)\b/);
      expect(code, `${name}: variant="unstyled"`).not.toMatch(/variant\s*=\s*["']unstyled["']/);
      expect(code, `${name}: clickable <div> or <span>`).not.toMatch(/<(?:div|span)\b[^>]*\bonClick\s*=/);
      if (name !== 'VisionWorkspace.tsx') {
        expect(code, `${name}: <style> allowed only in VisionWorkspace.tsx`).not.toMatch(/<style\b/);
      }
    }
  });

  it('uses theme tokens without hardcoded colors in TSX or pluginStyles.ts', () => {
    for (const name of tsxFiles) {
      const code = readFileSync(join(uiDir, name), 'utf8');
      expect(code, `${name}: hardcoded hex/rgb color`).not.toMatch(/#[0-9a-fA-F]{3,8}\b|rgba?\(/);
    }
    const styles = readFileSync(join(uiDir, 'pluginStyles.ts'), 'utf8');
    expect(styles, 'pluginStyles.ts: hardcoded hex/rgb color').not.toMatch(/#[0-9a-fA-F]{3,8}\b|rgba?\(/);
  });

  it('keeps all font sizes in pluginStyles.ts >= 14px', () => {
    const styles = readFileSync(join(uiDir, 'pluginStyles.ts'), 'utf8');
    for (const match of styles.matchAll(/font-size:\s*([0-9]+(?:\.[0-9]+)?)px/gi)) {
      expect(Number(match[1]), `pluginStyles.ts: font-size ${match[0]}`).toBeGreaterThanOrEqual(14);
    }
  });

  it('restricts inline style={{}} to dynamic ROI/trajectory geometry files', () => {
    const allowed = new Set(['CaptureReviewModals.tsx', 'StickTrajectory.tsx', 'VisionWorkspace.tsx']);
    for (const name of tsxFiles) {
      if (allowed.has(name)) continue;
      const code = readFileSync(join(uiDir, name), 'utf8');
      expect(code, `${name}: unexpected inline style={{}}`).not.toMatch(/style\s*=\s*\{\{/);
    }
  });

  it('uses Title Case for all tab labels', () => {
    const checker = resolve('../../../tools/check-tab-titles.mjs');
    const out = execFileSync(process.execPath, [checker, '--check', '--root', uiDir], { encoding: 'utf8' });
    expect(out).toContain('OK:');
  });
});
