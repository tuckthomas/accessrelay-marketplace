import { React, DataTable, Disclosure, MetricGrid, MetricTile } from './host.js';

type Timing = {
  correctionMs: number;
  pendingDirection?: 'early' | 'late';
  pendingCount: number;
  requiredCount: number;
  consecutiveMisses: number;
  missDirection?: 'early' | 'late';
  atLimit: boolean;
  evidenceExpiresUtc?: string;
};

type Entry = {
  runId: string;
  sessionGeneration: number;
  configurationKey: string;
  profileId: string;
  receiptId: number;
  shotToken: number;
  timingGroup: 'stationary' | 'minimalGreen' | 'moving';
  effectiveTiming: string;
  adjustedTiming: boolean;
  effectiveCorrectionMs: number;
  nextCorrectionMs: number;
  nextMinimalGreenCorrectionMs?: number;
  normalTiming?: Timing;
  minimalGreenTiming?: Timing;
};

const grade = (value: string) => ({
  early: 'Early', late: 'Late', slightlyEarly: 'Slightly early', slightlyLate: 'Slightly late',
} as Record<string, string>)[value] ?? value;

function detail(timing?: Timing) {
  if (!timing) return 'Starting correction';
  const fresh = timing.evidenceExpiresUtc && Date.parse(timing.evidenceExpiresUtc) > Date.now();
  if (fresh && timing.pendingDirection)
    return `${grade(timing.pendingDirection)} · ${timing.pendingCount} of ${timing.requiredCount} confirmations`;
  const run = fresh && timing.consecutiveMisses > 1 && timing.missDirection
    ? `${timing.consecutiveMisses} consecutive ${grade(timing.missDirection)} grades` : '';
  return [run, timing.atLimit && 'Limit reached'].filter(Boolean).join(' · ') || 'No pending grades';
}

// The transient shot message clears at the next press. Keep the last accepted
// corrections in view, using only this profile, configuration and session.
export function TimingFeedback({ latest, history, profileId, configurationKey, generation, normalMs, seedMs }: {
  latest?: Entry; history?: Entry[]; profileId: string; configurationKey: string;
  generation: number; normalMs: number; seedMs: number;
}) {
  const current = (entry: Entry) => entry.sessionGeneration === generation && entry.profileId === profileId
    && entry.configurationKey === configurationKey;
  const active = latest && current(latest) ? latest : undefined;
  const minimal = active?.minimalGreenTiming;
  const changes = (active && Array.isArray(history) ? history : []).flatMap(entry => {
    if (!entry.adjustedTiming || !current(entry) || entry.runId !== active?.runId || entry.timingGroup === 'moving') return [];
    const deep = entry.timingGroup === 'minimalGreen';
    const before = entry.effectiveCorrectionMs;
    const after = deep ? entry.nextMinimalGreenCorrectionMs : entry.nextCorrectionMs;
    if (!Number.isFinite(before) || after == null || !Number.isFinite(after) || before === after) return [];
    return [{
      key: String(entry.receiptId),
      cells: [`#${entry.shotToken}`, deep ? 'Minimal green' : 'Normal', grade(entry.effectiveTiming),
        `${before.toFixed(1)} → ${after.toFixed(1)} ms`],
    }];
  }).reverse();

  return <>
    <MetricGrid columns={2}>
      <MetricTile label="Normal timing" value={normalMs.toFixed(1)} unit="ms" detail={detail(active?.normalTiming)} />
      <MetricTile label="Minimal-green timing" value={(minimal?.correctionMs ?? normalMs + seedMs).toFixed(1)}
        unit="ms" detail={detail(minimal)} />
    </MetricGrid>
    {changes.length > 0 && (
      <Disclosure title={`Timing adjustments (${changes.length})`}>
        <DataTable caption="Timing changes this session, newest first"
          headers={['Shot', 'Group', 'Grade', 'Correction']} rows={changes} />
      </Disclosure>
    )}
  </>;
}
