import {
  React, Badge, Card, Checkbox, Field, Input, Meter, MetricGrid, MetricTile, Notice, Select, SelectOption, StatusText,
  useState, type VisionWorkspaceProps,
} from './host.js';
import { pluginStyles } from './pluginStyles.js';

export function Nba2k27AutopilotWorkspace(_props: VisionWorkspaceProps) {
  const [midRangeTarget, setMidRangeTarget] = useState(600);
  const [threePointTarget, setThreePointTarget] = useState(600);
  const [defenseMode, setDefenseMode] = useState('sagZone');
  const [autoRematch, setAutoRematch] = useState(true);

  return <div className="page-stack">
    <style>{pluginStyles}</style>
    <Card
      title="Autopilot shooting goals"
      description="Offline Street Kings planner for sequential shooting goals. Uses no jersey colors and no defensive matchup arrow."
    >
      <div className="stack">
        <Notice tone="info">
          Offline planner and goal engine are ready. Hands-free live controller output waits for the Studio autopilot host contract and kill-switch.
        </Notice>
        <MetricGrid columns={2}>
          <MetricTile label="Goal 1 · Mid-Range" value={0} unit={'/ ' + midRangeTarget} detail="Safe band: 12–20 ft">
            <Meter value={0} max={Math.max(1, midRangeTarget)} label="Mid-range progress" />
          </MetricTile>
          <MetricTile label="Goal 2 · 3-Point" value={0} unit={'/ ' + threePointTarget} detail="Safe band: 24.5–27.5 ft">
            <Meter value={0} max={Math.max(1, threePointTarget)} label="Three-point progress" />
          </MetricTile>
        </MetricGrid>
        <Field label="Mid-range target makes">
          <Input
            type="number"
            min={1}
            max={10000}
            value={midRangeTarget}
            onChange={event => setMidRangeTarget(Math.max(1, Number(event.target.value) || 600))}
          />
        </Field>
        <Field label="Three-point target makes">
          <Input
            type="number"
            min={1}
            max={10000}
            value={threePointTarget}
            onChange={event => setThreePointTarget(Math.max(1, Number(event.target.value) || 600))}
          />
        </Field>
        <Field
          label="Street Kings defense strategy"
          hint="Both options avoid jersey color detection and the defensive matchup arrow."
        >
          <Select value={defenseMode} onValueChange={setDefenseMode}>
            <SelectOption value="sagZone">Sag / paint zone (fastest possessions)</SelectOption>
            <SelectOption value="ballHandler">Shade opponent ball-handler</SelectOption>
          </Select>
        </Field>
        <label className="check-row">
          <Checkbox checked={autoRematch} onChange={event => setAutoRematch(event.target.checked)} />
          Advance post-game rematch prompts automatically
        </label>
        <StatusText>
          Required add-ons installed automatically via Marketplace prerequisites:
        </StatusText>
        <div className="autopilot-prerequisites">
          <Badge tone="neutral">Auto-Green</Badge>
          <Badge tone="neutral">Lockdown Defender</Badge>
          <Badge tone="neutral">Quick Stop</Badge>
        </div>
      </div>
    </Card>
  </div>;
}
