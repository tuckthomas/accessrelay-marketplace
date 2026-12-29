import * as React from 'react';
import type { GameUiHost } from '@accessrelay/plugin-ui';

export function createTestHost(): GameUiHost {
  const noop = () => null;
  const Box = ({ children }: { children?: React.ReactNode }) => <div>{children}</div>;
  const Button = ({ children, onClick, disabled, type = 'button', 'aria-label': ariaLabel }: any) => (
    <button type={type} disabled={disabled} aria-label={ariaLabel} onClick={onClick}>{children}</button>
  );
  const Card = ({ title, description, actions, children }: any) => (
    <section>
      {title && <h2>{title}</h2>}
      {description && <p>{description}</p>}
      {actions}
      {children}
    </section>
  );
  const Field = ({ label, hint, children }: any) => (
    <label>
      <span>{label}</span>
      {children}
      {hint && <small>{hint}</small>}
    </label>
  );
  const Input = (props: any) => <input {...props} />;
  const Textarea = (props: any) => <textarea {...props} />;
  const Select = ({ value, onValueChange, children }: any) => (
    <select value={value} onChange={e => onValueChange?.(e.target.value)}>{children}</select>
  );
  const SelectOption = ({ value, children }: any) => <option value={value}>{children}</option>;
  const Tabs = ({ items, value, onChange, ariaLabel }: any) => (
    <div role="tablist" aria-label={ariaLabel}>
      {items.map((item: any) => (
        <button key={item.id} role="tab" aria-selected={value === item.id} onClick={() => onChange(item.id)}>
          {item.label}
        </button>
      ))}
    </div>
  );
  const Toggle = ({ label, checked, onChange }: any) => (
    <label>
      <input type="checkbox" checked={!!checked} onChange={e => onChange?.(e.target.checked)} />
      {label}
    </label>
  );
  const Badge = ({ children }: any) => <span>{children}</span>;
  const Notice = ({ children }: any) => <div role="note">{children}</div>;
  const StatusText = ({ children }: any) => <span>{children}</span>;
  const EmptyState = ({ title, description }: any) => <div><h3>{title}</h3><p>{description}</p></div>;
  const KeyValueList = ({ items }: any) => (
    <dl>{items.map((i: any) => <div key={i.label}><dt>{i.label}</dt><dd>{i.value}</dd></div>)}</dl>
  );
  const ConfirmDialog = ({ open, title, description, confirmLabel, onConfirm, onClose }: any) =>
    open ? <div role="dialog"><h3>{title}</h3><p>{description}</p><button onClick={onConfirm}>{confirmLabel}</button><button onClick={onClose}>Cancel</button></div> : null;
  const Disclosure = ({ title, children }: any) => <details><summary>{title}</summary>{children}</details>;
  const Modal = ({ open, title, children }: any) => open ? <div role="dialog"><h3>{title}</h3>{children}</div> : null;
  const Icon = () => null;
  const DataTable = Box;

  return {
    apiVersion: 1,
    React,
    GameplayPreview: noop as any,
    notifications: { post: () => {}, withdraw: () => {} },
    ui: {
      Badge, Button, Card, ConfirmDialog, DataTable, Disclosure, EmptyState,
      Field, Icon, Input, KeyValueList, Modal, Notice, Select, SelectOption,
      StatusText, Tabs, Textarea, Toggle,
    } as any,
  };
}
