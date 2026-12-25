import type { GameUiHost } from '@accessrelay/plugin-ui';
export type { SidebarPageProps, WorkspacePluginEvent } from '@accessrelay/plugin-ui';

// Values come from Studio's single React instance and shared component library.
// No copy of React or of Studio's controls is bundled with the plugin.
export let React: GameUiHost['React'];
export let useState: GameUiHost['React']['useState'];
export let useEffect: GameUiHost['React']['useEffect'];
export let useRef: GameUiHost['React']['useRef'];
export let notifications: GameUiHost['notifications'];
export let Badge: GameUiHost['ui']['Badge'];
export let Button: GameUiHost['ui']['Button'];
export let Card: GameUiHost['ui']['Card'];
export let ConfirmDialog: GameUiHost['ui']['ConfirmDialog'];
export let DataTable: GameUiHost['ui']['DataTable'];
export let Disclosure: GameUiHost['ui']['Disclosure'];
export let EmptyState: GameUiHost['ui']['EmptyState'];
export let Field: GameUiHost['ui']['Field'];
export let Icon: GameUiHost['ui']['Icon'];
export let Input: GameUiHost['ui']['Input'];
export let KeyValueList: GameUiHost['ui']['KeyValueList'];
export let Modal: GameUiHost['ui']['Modal'];
export let Notice: GameUiHost['ui']['Notice'];
export let Select: GameUiHost['ui']['Select'];
export let SelectOption: GameUiHost['ui']['SelectOption'];
export let StatusText: GameUiHost['ui']['StatusText'];
export let Tabs: GameUiHost['ui']['Tabs'];
export let Textarea: GameUiHost['ui']['Textarea'];
export let Toggle: GameUiHost['ui']['Toggle'];

export function bindHost(host: GameUiHost) {
  if (host.apiVersion !== 1) throw new Error('This plugin requires Studio UI API 1.');
  React = host.React;
  ({ useState, useEffect, useRef } = host.React);
  notifications = host.notifications;
  ({
    Badge, Button, Card, ConfirmDialog, DataTable, Disclosure, EmptyState,
    Field, Icon, Input, KeyValueList, Modal, Notice, Select, SelectOption,
    StatusText, Tabs, Textarea, Toggle,
  } = host.ui);
}
