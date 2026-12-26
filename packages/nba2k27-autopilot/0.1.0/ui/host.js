export let React;
export let useState;
export let Badge;
export let Card;
export let Checkbox;
export let Field;
export let Input;
export let Meter;
export let MetricGrid;
export let MetricTile;
export let Notice;
export let Select;
export let SelectOption;
export let StatusText;
export function bindHost(host) {
    if (host.apiVersion !== 1)
        throw new Error('This plugin requires Studio UI API 1.');
    React = host.React;
    ({ useState } = host.React);
    ({
        Badge, Card, Checkbox, Field, Input, Meter, MetricGrid, MetricTile, Notice, Select, SelectOption, StatusText,
    } = host.ui);
}
