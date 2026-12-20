import { React, DataTable, Disclosure, MetricGrid, MetricTile } from './host.js';

type Timing = {
  correctionMs: number;
  pendingDirection?: 'early' | 'late';
  pendingCount: number;
  requiredCount: number;
  consecutiveMisses: number;
  missDirection?: 'early' | 'late';
  atLimit: boolean;
};

type Entry = {
  runId: string;
  sessionGeneration: number;
  configurationKey: string;
  profileId: string;
  receiptId: number;
  shotToken: number;
  timingGroup: 'stationary' | 'minimalGreen' | 'moving' | 'pose';
  poseGroup?: string;
  calibrationGroup?: string;
  effectiveTiming: string;
  adjustedTiming: boolean;
  effectiveCorrectionMs: number;
  nextCorrectionMs: number;
  nextMinimalGreenCorrectionMs?: number;
  nextMovingCorrectionMs?: number;
  normalTiming?: Timing;
  minimalGreenTiming?: Timing;
};

const grade = (value: string) => ({
  early: 'Early', late: 'Late', slightlyEarly: 'Slightly early', slightlyLate: 'Slightly late',
} as Record<string, string>)[value] ?? value;

export const milliseconds = new Intl.NumberFormat('en-US', {
  minimumFractionDigits: 1, maximumFractionDigits: 3, useGrouping: false,
}).format;

function groupName(entry: Entry) {
  const labels: Record<string, string> = {
    minimalGreen: 'Minimal green', stationary: 'Stationary', pullUp: 'Pull-up',
    fadeaway: 'Fadeaway', catch: 'Catch', contest: 'Possible contest',
  };
  if (entry.calibrationGroup === 'match.quickStop') return 'Quick stop';
  if (entry.calibrationGroup === 'match.sprintRelease') return 'Sprint release';
  if (entry.timingGroup === 'moving') return 'Moving';
  return entry.poseGroup?.split('.').map(part => labels[part]).filter(Boolean).join(' · ')
    || (entry.timingGroup === 'minimalGreen' ? 'Minimal green' : 'Normal');
}

function detail(timing?: Timing) {
  if (!timing) return 'Starting correction';
  if (timing.pendingDirection)
    return `${grade(timing.pendingDirection)} · ${timing.pendingCount} of ${timing.requiredCount} confirmations`;
  const run = timing.consecutiveMisses > 1 && timing.missDirection
    ? `${timing.consecutiveMisses} consecutive ${grade(timing.missDirection)} grades` : '';
  return [run, timing.atLimit && 'Limit reached'].filter(Boolean).join(' · ') || 'No pending grades';
}

// The transient shot message clears at the next press. Keep the last accepted
// corrections in view, using only this profile, configuration and session.
export function TimingFeedback({ latest, history, profileId, configurationKey, generation, normalMs, seedMs, tuning, savedMinimalMs }: {
  latest?: Entry; history?: Entry[]; profileId: string; configurationKey: string;
  generation: number; normalMs: number; seedMs: number; tuning: boolean; savedMinimalMs?: number;
}) {
  const current = (entry: Entry) => entry.sessionGeneration === generation && entry.profileId === profileId
    && entry.configurationKey === configurationKey;
  const active = latest && current(latest) ? latest : undefined;
  const minimal = active?.minimalGreenTiming;
  const changes = (active && Array.isArray(history) ? history : []).flatMap(entry => {
    if (!entry.adjustedTiming || !current(entry) || entry.runId !== active?.runId) return [];
    const deep = entry.timingGroup === 'minimalGreen';
    const before = entry.effectiveCorrectionMs;
    const after = deep ? entry.nextMinimalGreenCorrectionMs
      : entry.timingGroup === 'pose' || entry.timingGroup === 'moving' ? entry.nextMovingCorrectionMs : entry.nextCorrectionMs;
    if (!Number.isFinite(before) || after == null || !Number.isFinite(after) || before === after) return [];
    return [{
      key: String(entry.receiptId),
      cells: [`#${entry.shotToken}`, groupName(entry), grade(entry.effectiveTiming),
        `${milliseconds(before)} → ${milliseconds(after)} ms`],
    }];
  }).reverse();

  return <>
    <MetricGrid columns={2}>
      <MetricTile label="Normal timing" value={milliseconds(normalMs)} unit="ms" detail={tuning ? detail(active?.normalTiming) : 'Auto-tuning off'} />
      <MetricTile label="Minimal-green timing" value={milliseconds(minimal?.correctionMs ?? savedMinimalMs ?? normalMs + seedMs)}
        unit="ms" detail={tuning ? detail(minimal) : 'Auto-tuning off'} />
    </MetricGrid>
    {changes.length > 0 && (
      <Disclosure title={`Timing adjustments (${changes.length})`}>
        <DataTable caption="Timing changes this session, newest first"
          headers={['Shot', 'Group', 'Grade', 'Correction']} rows={changes} />
      </Disclosure>
    )}
  </>;
}
