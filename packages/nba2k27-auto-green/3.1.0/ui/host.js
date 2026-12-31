// Values come from Studio's single React instance and shared component library.
// No copy of React or of Studio's controls is bundled with the plugin.
export let React;
export let useState;
export let useEffect;
export let useRef;
export let GameplayPreview;
export let PoseModelPicker;
export let ControllerTrainer;
export let ProfilePicker;
export let Select;
export let SelectGroup;
export let SelectOption;
export let Input;
export let Slider;
export let Checkbox;
export let Badge;
export let Button;
export let Card;
export let DataTable;
export let DirtyFormFooter;
export let DiscardDialog;
export let Disclosure;
export let EmptyState;
export let Field;
export let Icon;
export let KeyValueList;
export let ListRow;
export let MetricGrid;
export let MetricTile;
export let Modal;
export let Notice;
export let SelectableCard;
export let StatusText;
export let Tabs;
export let Toggle;
export let hasUnsavedChanges;
export let useUnsavedChanges;
export let humanize;
export function bindHost(host) {
    if (host.apiVersion !== 1)
        throw new Error('This plugin requires Studio UI API 1.');
    React = host.React;
    ({ useState, useEffect, useRef } = host.React);
    GameplayPreview = host.GameplayPreview;
    PoseModelPicker = host.PoseModelPicker;
    ControllerTrainer = host.ControllerTrainer;
    ({
        ProfilePicker, Select, SelectGroup, SelectOption, Input, Slider, Checkbox, Badge, Button, Card,
        DataTable, DirtyFormFooter, DiscardDialog, Disclosure, EmptyState, Field, Icon,
        KeyValueList, ListRow, MetricGrid, MetricTile, Modal, Notice, SelectableCard,
        StatusText, Tabs, Toggle, hasUnsavedChanges, useUnsavedChanges, humanize,
    } = host.ui);
}
