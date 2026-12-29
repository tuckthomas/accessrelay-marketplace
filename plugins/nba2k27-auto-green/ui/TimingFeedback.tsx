import { React, DataTable, Disclosure, MetricTile } from './host.js';

type Timing = {
  correctionMs: number;
  pendingDirection?: 'early' | 'late';
  pendingCount: number;
  requiredCount: number;
  consecutiveMisses: number;
  missDirection?: 'early' | 'late';
};

type Entry = {
  runId: string;
  sessionGeneration: number;
  configurationKey: string;
  profileId: string;
  receiptId: number;
  shotToken: number;
  timingGroup: 'stationary' | 'minimalGreen' | 'moving' | 'pose' | 'postFade';
  poseGroup?: string;
  movement?: { quickStop?: boolean; sprintReleaseMs?: number };
  effectiveTiming: string;
  adjustedTiming: boolean;
  effectiveCorrectionMs: number;
  nextCorrectionMs: number;
  normalTiming?: Timing;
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
  if (entry.movement?.quickStop) return 'Quick stop';
  if (entry.movement?.sprintReleaseMs != null && entry.movement.sprintReleaseMs <= 250) return 'Sprint release';
  if (entry.timingGroup === 'postFade') return 'Post fade';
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
  return run || 'No pending grades';
}

// The transient shot message clears at the next press. Keep the last accepted
// corrections in view, using only this profile, configuration and session.
export function TimingFeedback({ latest, history, profileId, configurationKey, generation, correctionMs, tuning }: {
  latest?: Entry; history?: Entry[]; profileId: string; configurationKey: string;
  generation: number; correctionMs: number; tuning: boolean;
}) {
  const current = (entry: Entry) => entry.sessionGeneration === generation && entry.profileId === profileId
    && entry.configurationKey === configurationKey;
  const active = latest && current(latest) ? latest : undefined;
  const changes = (active && Array.isArray(history) ? history : []).flatMap(entry => {
    if (!entry.adjustedTiming || !current(entry) || entry.runId !== active?.runId) return [];
    const before = entry.effectiveCorrectionMs;
    const after = entry.nextCorrectionMs;
    if (!Number.isFinite(before) || after == null || !Number.isFinite(after) || before === after) return [];
    return [{
      key: String(entry.receiptId),
      cells: [`#${entry.shotToken}`, groupName(entry), grade(entry.effectiveTiming),
        `${milliseconds(before)} → ${milliseconds(after)} ms`],
    }];
  }).reverse();

  return <>
    <MetricTile label="Mode timing" value={milliseconds(correctionMs)} unit="ms" detail={tuning ? detail(active?.normalTiming) : 'Auto-tuning off'} />
    {changes.length > 0 && (
      <Disclosure title={`Timing adjustments (${changes.length})`}>
        <DataTable caption="Timing changes this session, newest first"
          headers={['Shot', 'Shot type', 'Grade', 'Correction']} rows={changes} />
      </Disclosure>
    )}
  </>;
}
