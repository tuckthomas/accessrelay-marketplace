import type { GameUiHost } from '@accessrelay/plugin-ui';
export type { PageProps, VisionWorkspaceProps } from '@accessrelay/plugin-ui';

export let React: GameUiHost['React'];
export let useState: GameUiHost['React']['useState'];
export let useEffect: GameUiHost['React']['useEffect'];
export let Badge: GameUiHost['ui']['Badge'];
export let Button: GameUiHost['ui']['Button'];
export let Card: GameUiHost['ui']['Card'];
export let Checkbox: GameUiHost['ui']['Checkbox'];
export let Field: GameUiHost['ui']['Field'];
export let Input: GameUiHost['ui']['Input'];
export let Meter: GameUiHost['ui']['Meter'];
export let MetricGrid: GameUiHost['ui']['MetricGrid'];
export let MetricTile: GameUiHost['ui']['MetricTile'];
export let Notice: GameUiHost['ui']['Notice'];
export let Select: GameUiHost['ui']['Select'];
export let SelectOption: GameUiHost['ui']['SelectOption'];
export let Slider: GameUiHost['ui']['Slider'];
export let Toggle: GameUiHost['ui']['Toggle'];
export let StatusText: GameUiHost['ui']['StatusText'];

export function bindHost(host: GameUiHost) {
  if (host.apiVersion !== 1) throw new Error('This plugin requires Studio UI API 1.');
  React = host.React;
  ({ useState, useEffect } = host.React);
  ({
    Badge, Button, Card, Checkbox, Field, Input, Meter, MetricGrid, MetricTile, Notice, Select, SelectOption, Slider, StatusText, Toggle,
  } = host.ui);
}
