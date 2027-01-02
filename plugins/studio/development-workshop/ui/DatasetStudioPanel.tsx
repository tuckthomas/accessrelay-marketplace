import {
  React, Badge, Button, Card, ConfirmDialog, EmptyState, Field, Input, KeyValueList, Notice, Select, SelectOption,
  StatusText, useEffect, useRef, useState,
} from './host.js';
import type { SidebarPageProps } from './host.js';

export type DatasetClassDef = {
  id: string;
  label: string;
  primitive: 'circle' | 'box' | 'polygon' | 'frame-tag' | 'text-region';
  colorToken: string;
  shortcut?: string;
  maxPerItem?: number;
  helpText?: string;
};

export type DatasetFrameStateDef = {
  id: string;
  label: string;
  shortcut?: string;
  colorToken: string;
};

export type DatasetSessionFieldDef = {
  id: string;
  label: string;
  kind: 'enum' | 'text' | 'boolean';
  options?: string[];
};

export type DatasetSchema = {
  schemaVersion: number;
  id: string;
  pluginId: string;
  title: string;
  description?: string;
  guidelines?: string[];
  storage: { format: string; blindSplitNames?: string[] };
  temporal?: { neighborOffsets?: number[] };
  frameStates?: DatasetFrameStateDef[];
  classes: DatasetClassDef[];
  sessionFields?: DatasetSessionFieldDef[];
};

type Annotation = {
  classId: string;
  primitive: DatasetClassDef['primitive'];
  boxNorm?: [number, number, number, number];
  circle?: [number, number, number];
  polygon?: [number, number][];
  text?: string;
  confidence?: number;
};

type SessionInfo = {
  sessionId: string;
  split: string;
  itemCount: number;
  reviewCounts: Record<string, number>;
  sourceFormat: string;
  metadata: Record<string, unknown>;
};

type QueueEntry = {
  sessionId: string;
  itemId: string;
  split: string;
  review: string;
  frameState: string;
  annotationCount: number;
  sourceFormat: string;
};

type ItemDetail = {
  sessionId: string;
  itemId: string;
  split: string;
  review: string;
  frameState: string;
  revision: string;
  annotations: Annotation[];
  availableOffsets: number[];
  sourceFormat: string;
  metadata: Record<string, unknown>;
};

type AuditResult = {
  passed: boolean;
  totalItems: number;
  unreviewedItems: number;
  missingImages: number;
  badCoordinates: number;
  crossSplitDuplicates: number;
  heldOutOverlaps: number;
  issues: string[];
  warnings: string[];
};

function tokenVar(token?: string): string {
  switch (token) {
    case 'mint': return 'var(--mint)';
    case 'amber': return 'var(--amber)';
    case 'danger': return 'var(--danger)';
    case 'neutral': return 'var(--muted)';
    case 'info':
    case 'accent':
    default: return 'var(--accent)';
  }
}

export function DatasetStudioPanel({ command }: { command: SidebarPageProps['command'] }) {
  const [schemas, setSchemas] = useState<DatasetSchema[]>([]);
  const [schemaId, setSchemaId] = useState('');
  const [datasetDir, setDatasetDir] = useState('');
  const [sessions, setSessions] = useState<SessionInfo[]>([]);
  const [sessionId, setSessionId] = useState('');
  const [filter, setFilter] = useState('unreviewed');
  const [queue, setQueue] = useState<QueueEntry[]>([]);
  const [queueIndex, setQueueIndex] = useState(0);
  const [queueTotal, setQueueTotal] = useState(0);
  // What is on screen. The fields above can already name another dataset.
  const [loaded, setLoaded] = useState({ schemaId: '', datasetDir: '' });
  const [leaving, setLeaving] = useState<(() => void) | null>(null);
  const request = useRef(0);
  const [item, setItem] = useState<ItemDetail | null>(null);
  const [annotations, setAnnotations] = useState<Annotation[]>([]);
  const [frameState, setFrameState] = useState('');
  const [activeClassId, setActiveClassId] = useState('');
  const [activeOffset, setActiveOffset] = useState(0);
  const [imageUrl, setImageUrl] = useState('');
  const [imageNote, setImageNote] = useState('');
  const [metaDraft, setMetaDraft] = useState<Record<string, string>>({});
  const [audit, setAudit] = useState<AuditResult | null>(null);
  const [busy, setBusy] = useState('');
  const [message, setMessage] = useState('');
  const [error, setError] = useState('');
  const dragStart = useRef<[number, number] | null>(null);
  const [draftBox, setDraftBox] = useState<[number, number, number, number] | null>(null);

  const schema = schemas.find(s => s.id === schemaId) ?? null;
  const activeClass = schema?.classes.find(c => c.id === activeClassId) ?? schema?.classes[0] ?? null;
  const currentEntry = queue[queueIndex] ?? null;
  const dirty = !!item && (frameState !== (item.frameState || '') || JSON.stringify(annotations) !== JSON.stringify(item.annotations ?? []));

  // Ask before another picture replaces boxes that were not saved.
  function leave(action: () => void) {
    if (dirty) setLeaving(() => action);
    else action();
  }

  function closeDataset() {
    request.current++;
    setSessions([]); setSessionId(''); setQueue([]); setQueueIndex(0); setQueueTotal(0);
    setItem(null); setAnnotations([]); setFrameState(''); setImageUrl(''); setImageNote(''); setAudit(null); setMessage('');
  }

  async function callDataset(op: string, payload: Record<string, unknown> = {}) {
    return await command('datasetAction', { op, payload });
  }

  async function loadSchemas() {
    setBusy('schemas');
    setError('');
    try {
      const res = await callDataset('schemas') as { schemas?: DatasetSchema[] };
      const list = res?.schemas ?? [];
      setSchemas(list);
      if (list.length > 0 && !schemaId) {
        setSchemaId(list[0].id);
        setActiveClassId(list[0].classes[0]?.id ?? '');
      }
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : String(reason));
    } finally {
      setBusy('');
    }
  }

  useEffect(() => { void loadSchemas(); }, []);

  useEffect(() => {
    if (schema && !schema.classes.some(c => c.id === activeClassId)) {
      setActiveClassId(schema.classes[0]?.id ?? '');
    }
  }, [schemaId, schemas]);

  async function loadDataset(nextFilter?: string, nextSession?: string) {
    if (!schemaId || !datasetDir.trim()) return;
    const source = { schemaId, datasetDir: datasetDir.trim() };
    setBusy('load');
    setError('');
    setMessage('');
    try {
      const useFilter = nextFilter ?? filter;
      const sessRes = await callDataset('sessions', source) as { sessions?: SessionInfo[] };
      const sessList = sessRes?.sessions ?? [];
      const wanted = nextSession ?? sessionId;
      const useSession = sessList.some(s => s.sessionId === wanted) ? wanted : '';
      setSessions(sessList);
      setSessionId(useSession);
      setLoaded(source);
      const qRes = await callDataset('queue', {
        ...source,
        sessionId: useSession || undefined,
        filter: useFilter,
        offset: 0,
        limit: 200,
      }) as { items?: QueueEntry[]; total?: number };
      const entries = qRes?.items ?? [];
      setQueue(entries);
      setQueueTotal(qRes?.total ?? entries.length);
      setQueueIndex(0);
      if (entries.length > 0) {
        await loadItem(entries[0].sessionId, entries[0].itemId, source);
      } else {
        request.current++;
        setItem(null);
        setAnnotations([]);
        setImageUrl('');
        setImageNote('No items match the selected filter.');
      }
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : String(reason));
    } finally {
      setBusy('');
    }
  }

  async function loadItem(sid: string, iid: string, source = loaded) {
    const ticket = ++request.current;
    setError('');
    try {
      const detail = await callDataset('item', { ...source, sessionId: sid, itemId: iid }) as ItemDetail;
      if (ticket !== request.current) return;
      setItem(detail);
      setAnnotations(detail.annotations ?? []);
      setFrameState(detail.frameState || '');
      const nextMeta: Record<string, string> = {};
      for (const f of schema?.sessionFields ?? []) {
        const v = detail.metadata?.[f.id];
        nextMeta[f.id] = v == null ? '' : String(v);
      }
      setMetaDraft(nextMeta);
    } catch (reason) {
      if (ticket === request.current) setError(reason instanceof Error ? reason.message : String(reason));
      return;
    }
    await loadPicture(sid, iid, 0, source);
  }

  // The boxes stay as they are. They belong to the current picture, whichever one is shown.
  async function loadPicture(sid: string, iid: string, offset: number, source = loaded) {
    const ticket = ++request.current;
    try {
      const imgRes = await callDataset('image', { ...source, sessionId: sid, itemId: iid, offset }) as { available?: boolean; dataUrl?: string; message?: string };
      if (ticket !== request.current) return;
      setActiveOffset(offset);
      setImageUrl(imgRes?.available && imgRes.dataUrl ? imgRes.dataUrl : '');
      setImageNote(imgRes?.message || 'Image preview unavailable for this item.');
    } catch (reason) {
      if (ticket === request.current) setError(reason instanceof Error ? reason.message : String(reason));
    }
  }

  function show(index: number) {
    const entry = queue[index];
    if (!entry || busy !== '') return;
    leave(() => { setQueueIndex(index); void loadItem(entry.sessionId, entry.itemId); });
  }

  async function saveReview(review: string, advance: boolean, overrideState?: string, overrideAnns?: Annotation[]) {
    if (!item || busy !== '') return;
    setBusy('save');
    setError('');
    setMessage('');
    try {
      const useState = overrideState ?? frameState;
      const useAnns = overrideAnns ?? annotations;
      const saved = await callDataset('save', {
        ...loaded,
        sessionId: item.sessionId,
        itemId: item.itemId,
        expectedRevision: item.revision,
        review,
        frameState: useState || undefined,
        annotations: useAnns,
      }) as ItemDetail;
      setItem(saved);
      setAnnotations(saved.annotations ?? []);
      setFrameState(saved.frameState || '');
      setMessage(`Saved ${saved.sessionId}/${saved.itemId} (${saved.review}).`);
      if (advance && queueIndex + 1 < queue.length) {
        const nextIdx = queueIndex + 1;
        setQueueIndex(nextIdx);
        await loadItem(queue[nextIdx].sessionId, queue[nextIdx].itemId);
      }
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : String(reason));
    } finally {
      setBusy('');
    }
  }

  async function saveSessionMeta() {
    if (!item || !schema?.sessionFields?.length) return;
    setBusy('meta');
    setError('');
    setMessage('');
    try {
      const fields: Record<string, unknown> = {};
      for (const f of schema.sessionFields) {
        const raw = metaDraft[f.id] ?? '';
        fields[f.id] = f.kind === 'boolean' ? raw === 'true' : raw;
      }
      await callDataset('meta', {
        ...loaded,
        sessionId: item.sessionId,
        fields,
      });
      setMessage(`Updated session metadata for ${item.sessionId}.`);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : String(reason));
    } finally {
      setBusy('');
    }
  }

  async function runAudit() {
    if (!schemaId || !datasetDir.trim()) return;
    setBusy('audit');
    setError('');
    try {
      const res = await callDataset('audit', { schemaId, datasetDir: datasetDir.trim() }) as AuditResult;
      setAudit(res);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : String(reason));
    } finally {
      setBusy('');
    }
  }

  function svgNormPoint(e: React.PointerEvent<SVGSVGElement>): [number, number] {
    const rect = e.currentTarget.getBoundingClientRect();
    const x = Math.min(1, Math.max(0, (e.clientX - rect.left) / Math.max(rect.width, 1)));
    const y = Math.min(1, Math.max(0, (e.clientY - rect.top) / Math.max(rect.height, 1)));
    return [x, y];
  }

  function onPointerDown(e: React.PointerEvent<SVGSVGElement>) {
    if (!activeClass || activeClass.primitive === 'frame-tag' || activeOffset !== 0) return;
    const pt = svgNormPoint(e);
    e.currentTarget.setPointerCapture?.(e.pointerId);
    dragStart.current = pt;
    setDraftBox([pt[0], pt[1], 0, 0]);
  }

  function onPointerMove(e: React.PointerEvent<SVGSVGElement>) {
    if (!dragStart.current) return;
    const [sx, sy] = dragStart.current;
    const [cx, cy] = svgNormPoint(e);
    setDraftBox([Math.min(sx, cx), Math.min(sy, cy), Math.abs(cx - sx), Math.abs(cy - sy)]);
  }

  function onPointerUp() {
    if (!dragStart.current || !draftBox || !activeClass) {
      dragStart.current = null;
      setDraftBox(null);
      return;
    }
    const [x, y, w, h] = draftBox;
    dragStart.current = null;
    setDraftBox(null);
    if (w < 0.005 || h < 0.005) return;

    const nextAnn: Annotation = activeClass.primitive === 'circle'
      ? { classId: activeClass.id, primitive: 'circle', circle: [x + w / 2, y + h / 2, Math.max(w, h) / 2] }
      : activeClass.primitive === 'text-region'
        ? { classId: activeClass.id, primitive: 'text-region', boxNorm: [x, y, w, h], text: '' }
        : { classId: activeClass.id, primitive: 'box', boxNorm: [x, y, w, h] };

    setAnnotations(prev => {
      const same = prev.filter(a => a.classId === activeClass.id);
      if (activeClass.maxPerItem && same.length >= activeClass.maxPerItem) {
        const withoutOldest = prev.filter((a, i) => !(a.classId === activeClass.id && i === prev.findIndex(p => p.classId === activeClass.id)));
        return [...withoutOldest, nextAnn];
      }
      return [...prev, nextAnn];
    });
  }

  function toggleFrameTag(cls: DatasetClassDef) {
    setAnnotations(prev => prev.some(a => a.classId === cls.id)
      ? prev.filter(a => a.classId !== cls.id)
      : [...prev, { classId: cls.id, primitive: 'frame-tag' }]);
  }

  useEffect(() => {
    function onKey(e: KeyboardEvent) {
      // Keys belong to the control that has the focus. Enter on "Remove" must not approve the picture.
      if (e.target instanceof Element && e.target.closest('button, input, textarea, select, a, [role], [contenteditable]')) return;
      if (e.ctrlKey || e.altKey || e.metaKey || leaving || !item || !schema) return;
      if (e.key === 'Enter') {
        e.preventDefault();
        void saveReview('approved', true);
      } else if (e.key === 'ArrowRight') {
        show(queueIndex + 1);
      } else if (e.key === 'ArrowLeft') {
        show(queueIndex - 1);
      } else if (e.key === 'Backspace' || e.key === 'Delete') {
        setAnnotations([]);
      } else {
        const k = e.key.toUpperCase();
        const st = schema.frameStates?.find(s => s.shortcut?.toUpperCase() === k);
        if (st) {
          setFrameState(st.id);
          return;
        }
        const cls = schema.classes.find(c => c.shortcut?.toUpperCase() === k);
        if (cls) setActiveClassId(cls.id);
      }
    }
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [item, schema, queue, queueIndex, annotations, frameState, busy, leaving]);

  const offsets = schema?.temporal?.neighborOffsets ?? [0];

  return <div className="dw-stack">
    <ConfirmDialog
      open={!!leaving}
      title="Discard your changes to this picture?"
      description="The boxes and state you changed have not been saved."
      confirmLabel="Discard changes"
      onConfirm={() => { const action = leaving; setLeaving(null); action?.(); }}
      onClose={() => setLeaving(null)}
    />
    <Card
      title="Datasets & Labeling"
      description="Review and correct the pictures your plugins train on. Each plugin supplies its own labels and rules."
      actions={<div className="dw-row">
        <Button disabled={busy !== ''} onClick={() => void loadSchemas()}>Refresh schemas</Button>
        <Button disabled={busy !== '' || !schemaId || !datasetDir.trim()} busy={busy === 'audit'} onClick={() => void runAudit()}>Run audit</Button>
      </div>}
    >
      <div className="dw-stack">
        {error && <Notice tone="danger">{error}</Notice>}
        {message && <Notice tone="success">{message}</Notice>}
        {schemas.length === 0 ? (
          <EmptyState title="No dataset schemas discovered" description="Add a dataset-schema.json manifest to any plugin to enable native labeling and MCP review tools." />
        ) : (
          <div className="dw-grid-3">
            <Field label="Plugin schema">
              <Select value={schemaId} onValueChange={v => leave(() => { closeDataset(); setSchemaId(v); })}>
                {schemas.map(s => (
                  <SelectOption key={s.id} value={s.id}>{`${s.title} (${s.pluginId})`}</SelectOption>
                ))}
              </Select>
            </Field>
            <Field label="Dataset directory">
              <Input value={datasetDir} onChange={e => setDatasetDir(e.target.value)} placeholder="Path to dataset folder" />
            </Field>
            <Field label="Review filter">
              <Select value={filter} onValueChange={v => leave(() => { setFilter(v); if (datasetDir.trim()) void loadDataset(v, sessionId); })}>
                <SelectOption value="unreviewed">Needs review</SelectOption>
                <SelectOption value="auto">Auto / predicted</SelectOption>
                <SelectOption value="empty">Empty</SelectOption>
                <SelectOption value="human">Approved / human</SelectOption>
                <SelectOption value="all">All items</SelectOption>
              </Select>
            </Field>
          </div>
        )}
        {schemas.length > 0 && (
          <div className="dw-row">
            <Button variant="primary" busy={busy === 'load'} disabled={busy !== '' || !schemaId || !datasetDir.trim()} onClick={() => leave(() => void loadDataset())}>
              Load dataset
            </Button>
            {sessions.length > 0 && (
              <Field label="Session">
                <Select value={sessionId} onValueChange={v => leave(() => { setSessionId(v); void loadDataset(filter, v); })}>
                  <SelectOption value="">All sessions</SelectOption>
                  {sessions.map(s => (
                    <SelectOption key={s.sessionId} value={s.sessionId}>{`${s.sessionId} (${s.split}, ${s.itemCount})`}</SelectOption>
                  ))}
                </Select>
              </Field>
            )}
            {currentEntry && <Badge tone="neutral">{`${queueIndex + 1} / ${queue.length}${queueTotal > queue.length ? ` (${queueTotal} in total)` : ''}`}</Badge>}
          </div>
        )}
        {schema?.guidelines && schema.guidelines.length > 0 && (
          <Notice tone="info" title={schema.title}>
            <ul className="dw-ds-guidelines">
              {schema.guidelines.map((g, i) => <li key={i}>{g}</li>)}
            </ul>
          </Notice>
        )}
      </div>
    </Card>

    {audit && (
      <Card title="Dataset audit">
        <div className="dw-stack">
          <Badge tone={audit.passed ? 'success' : 'danger'}>{audit.passed ? 'Audit passed' : 'Issues found'}</Badge>
          <KeyValueList items={[
            { label: 'Total items', value: String(audit.totalItems) },
            { label: 'Unreviewed items', value: String(audit.unreviewedItems) },
            { label: 'Missing images', value: String(audit.missingImages) },
            { label: 'Invalid coordinates', value: String(audit.badCoordinates) },
            { label: 'Cross-split duplicates', value: String(audit.crossSplitDuplicates) },
            { label: 'Held-out overlaps', value: String(audit.heldOutOverlaps) },
          ]} />
          {audit.issues.length > 0 && <Notice tone="danger">{audit.issues.slice(0, 10).join('\n')}</Notice>}
          {audit.warnings.length > 0 && <Notice tone="warning">{audit.warnings.slice(0, 10).join('\n')}</Notice>}
        </div>
      </Card>
    )}

    {item && schema && (
      <div className="dw-grid-2">
        <Card
          title={`${item.sessionId} · ${item.itemId}`}
          description={`Split: ${item.split} · Review: ${item.review} · Format: ${item.sourceFormat}`}
          actions={<div className="dw-row">
            <Button disabled={busy !== '' || queueIndex <= 0} onClick={() => show(queueIndex - 1)}>Prev</Button>
            <Button disabled={busy !== '' || queueIndex + 1 >= queue.length} onClick={() => show(queueIndex + 1)}>Next</Button>
          </div>}
        >
          <div className="dw-stack">
            <div className="dw-row">
              {schema.classes.map(cls => cls.primitive === 'frame-tag' ? (
                <Button key={cls.id}
                  variant={annotations.some(a => a.classId === cls.id) ? 'primary' : 'secondary'}
                  onClick={() => toggleFrameTag(cls)}>
                  {`${cls.label}${cls.shortcut ? ` (${cls.shortcut})` : ''}`}
                </Button>
              ) : (
                <Button key={cls.id}
                  variant={activeClass?.id === cls.id ? 'primary' : 'secondary'}
                  onClick={() => setActiveClassId(cls.id)}>
                  {`${cls.label}${cls.shortcut ? ` (${cls.shortcut})` : ''}`}
                </Button>
              ))}
            </div>
            {activeClass?.helpText && <StatusText tone="muted">{activeClass.helpText}</StatusText>}

            {offsets.length > 1 && (
              <div className="dw-row">
                <StatusText tone="muted">Frame offset:</StatusText>
                {offsets.map(off => (
                  <Button key={off} variant={activeOffset === off ? 'primary' : 'secondary'}
                    onClick={() => void loadPicture(item.sessionId, item.itemId, off)}>
                    {off === 0 ? 'Current' : String(off)}
                  </Button>
                ))}
              </div>
            )}

            <div className="dw-ds-viewport">
              {imageUrl ? (
                <>
                  <img className="dw-ds-image" src={imageUrl} alt={`${item.sessionId} frame ${item.itemId}`} />
                  <svg className="dw-ds-overlay" viewBox="0 0 1 1" preserveAspectRatio="none"
                    onPointerDown={onPointerDown} onPointerMove={onPointerMove} onPointerUp={onPointerUp}>
                    {annotations.map((ann, idx) => {
                      const cls = schema.classes.find(c => c.id === ann.classId);
                      const stroke = tokenVar(cls?.colorToken);
                      if ((ann.primitive === 'box' || ann.primitive === 'text-region') && ann.boxNorm) {
                        const [x, y, w, h] = ann.boxNorm;
                        return <rect key={idx} x={x} y={y} width={w} height={h} fill="none" stroke={stroke} strokeWidth={0.004} />;
                      }
                      if (ann.primitive === 'circle' && ann.circle) {
                        const [cx, cy, r] = ann.circle;
                        return <circle key={idx} cx={cx} cy={cy} r={r} fill="none" stroke={stroke} strokeWidth={0.004} />;
                      }
                      return null;
                    })}
                    {draftBox && (
                      <rect x={draftBox[0]} y={draftBox[1]} width={draftBox[2]} height={draftBox[3]}
                        fill="none" stroke={tokenVar(activeClass?.colorToken)} strokeWidth={0.004} strokeDasharray="0.01 0.01" />
                    )}
                  </svg>
                </>
              ) : (
                <StatusText tone="muted">{imageNote || 'No preview image available.'}</StatusText>
              )}
            </div>

            <div className="dw-row">
              {schema.frameStates?.map(st => (
                <Button key={st.id} variant={frameState === st.id ? 'primary' : 'secondary'}
                  onClick={() => setFrameState(st.id)}>
                  {`${st.label}${st.shortcut ? ` (${st.shortcut})` : ''}`}
                </Button>
              ))}
              <Button disabled={busy !== ''} onClick={() => setAnnotations([])}>Clear</Button>
              <Button variant="primary" busy={busy === 'save'} disabled={busy !== ''}
                onClick={() => void saveReview('approved', true)}>
                Approve &amp; Next (Enter)
              </Button>
              <Button disabled={busy !== ''} onClick={() => {
                const emptyId = schema.frameStates?.find(s => s.id === 'empty' || s.id === 'none' || s.label.toLowerCase() === 'empty')?.id ?? 'empty';
                void saveReview('approved', true, emptyId, []);
              }}>
                Mark Empty
              </Button>
            </div>
          </div>
        </Card>

        <div className="dw-stack">
          <Card title={`Annotations (${annotations.length})`}>
            <div className="dw-stack">
              {annotations.length === 0 ? (
                <StatusText tone="muted">No annotations on this item. Drag on the image to add one.</StatusText>
              ) : annotations.map((ann, idx) => (
                <div key={idx} className="dw-stack">
                  <div className="dw-row">
                    <Badge tone="neutral">{ann.classId}</Badge>
                    <StatusText tone="muted">{ann.primitive}</StatusText>
                    <Button onClick={() => setAnnotations(prev => prev.filter((_, i) => i !== idx))}>Remove</Button>
                  </div>
                  {ann.primitive === 'text-region' && (
                    <Field label="Extracted text">
                      <Input value={ann.text ?? ''} onChange={e => {
                        const val = e.target.value;
                        setAnnotations(prev => prev.map((a, i) => i === idx ? { ...a, text: val } : a));
                      }} />
                    </Field>
                  )}
                </div>
              ))}
            </div>
          </Card>

          {schema.sessionFields && schema.sessionFields.length > 0 && (
            <Card title="Session metadata">
              <div className="dw-stack">
                {schema.sessionFields.map(f => f.kind === 'enum' ? (
                  <Field key={f.id} label={f.label}>
                    <Select value={metaDraft[f.id] ?? ''} onValueChange={v => setMetaDraft(prev => ({ ...prev, [f.id]: v }))}>
                      <SelectOption value="">Unset</SelectOption>
                      {(f.options ?? []).map(opt => <SelectOption key={opt} value={opt}>{opt}</SelectOption>)}
                    </Select>
                  </Field>
                ) : (
                  <Field key={f.id} label={f.label}>
                    <Input value={metaDraft[f.id] ?? ''} onChange={e => setMetaDraft(prev => ({ ...prev, [f.id]: e.target.value }))} />
                  </Field>
                ))}
                <Button busy={busy === 'meta'} disabled={busy !== ''} onClick={() => void saveSessionMeta()}>Save metadata</Button>
              </div>
            </Card>
          )}
        </div>
      </div>
    )}
  </div>;
}
