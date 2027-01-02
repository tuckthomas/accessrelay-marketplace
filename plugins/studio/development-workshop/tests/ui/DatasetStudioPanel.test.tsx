// @vitest-environment jsdom
import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { createTestHost } from './TestHost';
import { bindHost } from '../../ui/host';
import { DatasetStudioPanel, type DatasetSchema } from '../../ui/DatasetStudioPanel';

afterEach(cleanup);

const ballSchema: DatasetSchema = {
  schemaVersion: 1,
  id: 'nba2k27-ball-detector',
  pluginId: 'nba2k27-dribble-moves',
  title: 'NBA 2K27 Ball & Rim Detector',
  guidelines: ['Mark the ball in any player hand or in flight.'],
  storage: { format: 'ball-labels-v1', blindSplitNames: ['test'] },
  temporal: { neighborOffsets: [-2, -1, 0] },
  frameStates: [
    { id: 'visible', label: 'Visible', shortcut: 'V', colorToken: 'mint' },
    { id: 'empty', label: 'Empty', shortcut: 'E', colorToken: 'neutral' },
  ],
  classes: [
    { id: 'ball', label: 'Ball', primitive: 'box', colorToken: 'amber', shortcut: 'B', maxPerItem: 4 },
    { id: 'rim', label: 'Rim', primitive: 'box', colorToken: 'info', shortcut: 'R', maxPerItem: 1 },
  ],
  sessionFields: [{ id: 'ballSkin', label: 'Ball skin', kind: 'enum', options: ['classic-orange', 'galaxy'] }],
};

const invoiceSchema: DatasetSchema = {
  schemaVersion: 1,
  id: 'acme-invoice-ocr',
  pluginId: 'acme-invoices',
  title: 'Invoice OCR Extractor',
  guidelines: ['Highlight the grand total and enter the printed text.'],
  storage: { format: 'accessrelay-frames-v1', blindSplitNames: ['test'] },
  frameStates: [{ id: 'labeled', label: 'Labeled', colorToken: 'mint' }],
  classes: [
    { id: 'total', label: 'Invoice Total', primitive: 'text-region', colorToken: 'accent' },
    { id: 'urgent', label: 'Urgent', primitive: 'frame-tag', colorToken: 'danger' },
  ],
  sessionFields: [{ id: 'vendor', label: 'Vendor', kind: 'text' }],
};

describe('DatasetStudioPanel', () => {
  it('renders plugin-provided guidelines and classes for both 2K and business-app invoice OCR schemas', async () => {
    bindHost(createTestHost());
    const command = vi.fn(async (_action: string, args: any) => {
      if (args.op === 'schemas') return { schemas: [ballSchema, invoiceSchema] };
      if (args.op === 'sessions') return { sessions: [{ sessionId: 'batch-1', split: 'train', itemCount: 1, reviewCounts: { none: 1 }, sourceFormat: 'images', metadata: {} }] };
      if (args.op === 'queue') return { items: [{ sessionId: 'batch-1', itemId: 'page1', split: 'train', review: 'none', frameState: 'labeled', annotationCount: 1, sourceFormat: 'images' }] };
      if (args.op === 'item') return {
        sessionId: 'batch-1', itemId: 'page1', split: 'train', review: 'none', frameState: 'labeled',
        revision: 'rev1', sourceFormat: 'images', availableOffsets: [0], metadata: { vendor: 'Acme' },
        annotations: [{ classId: 'total', primitive: 'text-region', boxNorm: [0.5, 0.5, 0.2, 0.05], text: '$99.00' }],
      };
      if (args.op === 'image') return { available: false, message: 'Preview stub.' };
      if (args.op === 'save') return {
        sessionId: 'batch-1', itemId: 'page1', split: 'train', review: 'approved', frameState: 'labeled',
        revision: 'rev2', sourceFormat: 'images', availableOffsets: [0], metadata: { vendor: 'Acme' },
        annotations: args.payload.annotations,
      };
      return {};
    });

    render(<DatasetStudioPanel command={command} />);
    await waitFor(() => expect(screen.getByText('Mark the ball in any player hand or in flight.')).toBeTruthy());

    // Switch to business-app OCR schema
    const schemaSelect = screen.getByLabelText('Plugin schema');
    fireEvent.change(schemaSelect, { target: { value: 'acme-invoice-ocr' } });
    await waitFor(() => expect(screen.getByText('Highlight the grand total and enter the printed text.')).toBeTruthy());

    fireEvent.change(screen.getByLabelText('Dataset directory'), { target: { value: 'C:\\invoices' } });
    fireEvent.click(screen.getByRole('button', { name: 'Load dataset' }));

    await waitFor(() => expect(screen.getByLabelText('Extracted text')).toBeTruthy());
    fireEvent.change(screen.getByLabelText('Extracted text'), { target: { value: '$142.50' } });
    fireEvent.click(screen.getByRole('button', { name: /Urgent/ }));
    fireEvent.click(screen.getByRole('button', { name: /Approve/ }));

    await waitFor(() => expect(command).toHaveBeenCalledWith('datasetAction', expect.objectContaining({
      op: 'save',
      payload: expect.objectContaining({
        schemaId: 'acme-invoice-ocr',
        review: 'approved',
        annotations: expect.arrayContaining([
          expect.objectContaining({ classId: 'total', text: '$142.50' }),
          expect.objectContaining({ classId: 'urgent', primitive: 'frame-tag' }),
        ]),
      }),
    })));
  });

  const frames = ['10', '20'];
  function ballCommand(overrides: Record<string, (payload: any) => any> = {}) {
    return vi.fn(async (_action: string, { op, payload }: any) => {
      if (overrides[op]) return overrides[op](payload);
      const detail = {
        sessionId: 'game-1', itemId: payload.itemId, split: 'train', review: 'auto', frameState: 'visible', revision: `r${payload.itemId}`,
        sourceFormat: 'npz', availableOffsets: [-2, -1, 0], metadata: {},
        annotations: [{ classId: 'ball', primitive: 'box', boxNorm: [0.4, 0.5, 0.02, 0.03] }],
      };
      switch (op) {
        case 'schemas': return { schemas: [ballSchema, invoiceSchema] };
        case 'sessions': return { sessions: [{ sessionId: 'game-1', split: 'train', itemCount: 2, reviewCounts: {}, sourceFormat: 'npz', metadata: {} }] };
        case 'queue': return { total: 450, items: frames.map(itemId => ({ sessionId: 'game-1', itemId, split: 'train', review: 'auto', frameState: 'visible', annotationCount: 1, sourceFormat: 'npz' })) };
        case 'item': return detail;
        case 'image': return { available: true, dataUrl: `data:image/jpeg;base64,${payload.itemId}_${payload.offset}` };
        case 'save': return { ...detail, review: 'human', annotations: payload.annotations, frameState: payload.frameState };
        default: return {};
      }
    });
  }
  async function open(command: ReturnType<typeof ballCommand>) {
    bindHost(createTestHost());
    render(<DatasetStudioPanel command={command} />);
    await waitFor(() => expect(screen.getByText(ballSchema.guidelines![0])).toBeTruthy());
    fireEvent.change(screen.getByLabelText('Dataset directory'), { target: { value: 'D:\\balls' } });
    fireEvent.click(screen.getByRole('button', { name: 'Load dataset' }));
    await waitFor(() => expect(screen.getByRole('heading', { name: 'game-1 · 10' })).toBeTruthy());
    await waitFor(() => expect(picture()).toContain('10_0'));
  }
  const picture = () => (screen.getByRole('img') as HTMLImageElement).src;
  const saves = (command: ReturnType<typeof ballCommand>) => command.mock.calls.filter(([, args]) => args.op === 'save').map(([, args]) => args.payload);

  it('keeps unsaved boxes while the pictures before are shown', async () => {
    const command = ballCommand();
    await open(command);
    fireEvent.click(screen.getByRole('button', { name: 'Remove' }));
    fireEvent.click(screen.getByRole('button', { name: /Empty \(E\)/ }));
    fireEvent.click(screen.getByRole('button', { name: '-2' }));
    await waitFor(() => expect(picture()).toContain('10_-2'));
    expect(screen.getByText('Annotations (0)')).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: /Approve/ }));
    await waitFor(() => expect(saves(command)).toHaveLength(1));
    expect(saves(command)[0]).toMatchObject({ annotations: [], frameState: 'empty', expectedRevision: 'r10' });
  });

  it('approves with Enter only when no control has the focus, and only once at a time', async () => {
    let finish = (_: unknown) => {};
    const command = ballCommand({ save: () => new Promise(resolve => { finish = resolve; }) });
    await open(command);
    fireEvent.keyDown(screen.getByRole('button', { name: 'Run audit' }), { key: 'Enter' });
    fireEvent.keyDown(screen.getByRole('button', { name: 'Remove' }), { key: 'Delete' });
    fireEvent.keyDown(document.body, { key: 'e', ctrlKey: true });
    expect(saves(command)).toHaveLength(0);
    expect(screen.getByText('Annotations (1)')).toBeTruthy();
    fireEvent.keyDown(document.body, { key: 'Enter' });
    fireEvent.keyDown(document.body, { key: 'Enter' });
    await waitFor(() => expect(saves(command)).toHaveLength(1));
    expect(saves(command)[0].frameState).toBe('visible');
    finish({ sessionId: 'game-1', itemId: '10', split: 'train', review: 'human', frameState: 'visible', revision: 'r11', annotations: [], availableOffsets: [0], sourceFormat: 'npz', metadata: {} });
    await waitFor(() => expect(screen.getByRole('heading', { name: 'game-1 · 20' })).toBeTruthy());
  });

  it('asks before it drops unsaved boxes', async () => {
    const command = ballCommand();
    await open(command);
    fireEvent.click(screen.getByRole('button', { name: 'Remove' }));
    fireEvent.click(screen.getByRole('button', { name: 'Next' }));
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(screen.getByRole('heading', { name: 'game-1 · 10' })).toBeTruthy();
    expect(screen.getByText('Annotations (0)')).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Next' }));
    fireEvent.click(screen.getByRole('button', { name: 'Discard changes' }));
    await waitFor(() => expect(screen.getByRole('heading', { name: 'game-1 · 20' })).toBeTruthy());
    expect(saves(command)).toHaveLength(0);
  });

  it('saves to the dataset that was loaded and closes it when the schema changes', async () => {
    const command = ballCommand();
    await open(command);
    fireEvent.change(screen.getByLabelText('Dataset directory'), { target: { value: 'D:\\other' } });
    fireEvent.click(screen.getByRole('button', { name: /Approve/ }));
    await waitFor(() => expect(saves(command)).toHaveLength(1));
    expect(saves(command)[0]).toMatchObject({ datasetDir: 'D:\\balls', schemaId: ballSchema.id });
    await waitFor(() => expect(screen.getByRole('heading', { name: 'game-1 · 20' })).toBeTruthy());
    fireEvent.change(screen.getByLabelText('Plugin schema'), { target: { value: invoiceSchema.id } });
    await waitFor(() => expect(screen.queryByRole('heading', { name: /game-1/ })).toBeNull());
  });

  it('shows the picture that was asked for last and how much of the queue is loaded', async () => {
    const waiting: Record<string, (value: unknown) => void> = {};
    const command = ballCommand({ image: ({ itemId, offset }) => itemId === '10' && offset === 0
      ? { available: true, dataUrl: 'data:image/jpeg;base64,10_0' }
      : new Promise(resolve => { waiting[`${itemId}_${offset}`] = resolve; }) });
    await open(command);
    expect(screen.getByText('1 / 2 (450 in total)')).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: '-2' }));
    fireEvent.click(screen.getByRole('button', { name: '-1' }));
    await waitFor(() => expect(waiting['10_-1']).toBeTruthy());
    waiting['10_-1']({ available: true, dataUrl: 'data:image/jpeg;base64,10_-1' });
    await waitFor(() => expect(picture()).toContain('10_-1'));
    waiting['10_-2']({ available: true, dataUrl: 'data:image/jpeg;base64,10_-2' });
    await new Promise(resolve => setTimeout(resolve, 20));
    expect(picture()).toContain('10_-1');
  });
});
