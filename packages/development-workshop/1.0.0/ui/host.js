// Values come from Studio's single React instance and shared component library.
// No copy of React or of Studio's controls is bundled with the plugin.
export let React;
export let useState;
export let useEffect;
export let useRef;
export let notifications;
export let Badge;
export let Button;
export let Card;
export let ConfirmDialog;
export let DataTable;
export let Disclosure;
export let EmptyState;
export let Field;
export let Icon;
export let Input;
export let KeyValueList;
export let Modal;
export let Notice;
export let Select;
export let SelectOption;
export let StatusText;
export let Tabs;
export let Textarea;
export let Toggle;
export function bindHost(host) {
    if (host.apiVersion !== 1)
        throw new Error('This plugin requires Studio UI API 1.');
    React = host.React;
    ({ useState, useEffect, useRef } = host.React);
    notifications = host.notifications;
    ({
        Badge, Button, Card, ConfirmDialog, DataTable, Disclosure, EmptyState,
        Field, Icon, Input, KeyValueList, Modal, Notice, Select, SelectOption,
        StatusText, Tabs, Textarea, Toggle,
    } = host.ui);
}
