import type { GameUiHost } from '@accessrelay/plugin-ui';
export type { SidebarPageProps, WorkspacePluginEvent } from '@accessrelay/plugin-ui';

// Values come from Studio's single React instance and shared component library.
export let React: GameUiHost['React'];
export let useState: GameUiHost['React']['useState'];
export let useEffect: GameUiHost['React']['useEffect'];
export let notifications: GameUiHost['notifications'];
export let Badge: GameUiHost['ui']['Badge'];
export let Button: GameUiHost['ui']['Button'];
export let Card: GameUiHost['ui']['Card'];
export let Disclosure: GameUiHost['ui']['Disclosure'];
export let EmptyState: GameUiHost['ui']['EmptyState'];
export let Field: GameUiHost['ui']['Field'];
export let Input: GameUiHost['ui']['Input'];
export let KeyValueList: GameUiHost['ui']['KeyValueList'];
export let Notice: GameUiHost['ui']['Notice'];
export let Select: GameUiHost['ui']['Select'];
export let SelectOption: GameUiHost['ui']['SelectOption'];
export let StatusText: GameUiHost['ui']['StatusText'];
export let Toggle: GameUiHost['ui']['Toggle'];

export function bindHost(host: GameUiHost) {
  if (host.apiVersion !== 1) throw new Error('This add-on requires Studio UI API 1.');
  React = host.React;
  ({ useState, useEffect } = host.React);
  notifications = host.notifications;
  ({
    Badge, Button, Card, Disclosure, EmptyState, Field, Input,
    KeyValueList, Notice, Select, SelectOption, StatusText, Toggle,
  } = host.ui);
}
