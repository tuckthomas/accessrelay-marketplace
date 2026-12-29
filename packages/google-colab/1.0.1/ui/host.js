// Values come from Studio's single React instance and shared component library.
export let React;
export let useState;
export let useEffect;
export let notifications;
export let Badge;
export let Button;
export let Card;
export let Disclosure;
export let EmptyState;
export let Field;
export let Input;
export let KeyValueList;
export let Notice;
export let Select;
export let SelectOption;
export let StatusText;
export let Toggle;
export function bindHost(host) {
    if (host.apiVersion !== 1)
        throw new Error('This add-on requires Studio UI API 1.');
    React = host.React;
    ({ useState, useEffect } = host.React);
    notifications = host.notifications;
    ({
        Badge, Button, Card, Disclosure, EmptyState, Field, Input,
        KeyValueList, Notice, Select, SelectOption, StatusText, Toggle,
    } = host.ui);
}
