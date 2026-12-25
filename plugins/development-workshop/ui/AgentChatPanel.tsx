import {
  React, Badge, Button, Card, EmptyState, Field, Notice, StatusText, Textarea,
  useEffect, useRef, useState,
} from './host.js';
import type { SidebarPageProps } from './host.js';

export type ChatItem = {
  role: string;
  content: string;
  toolName?: string | null;
  toolCallId?: string | null;
};

export type ApprovalItem = {
  id: string;
  kind: string;
  title: string;
  preview: string;
  repo?: string | null;
  path?: string | null;
};

export function AgentChatPanel({
  command,
  subscribe,
  activeProviderId,
  approvalMode,
  initialTranscript,
  initialApproval,
}: {
  command: SidebarPageProps['command'];
  subscribe: SidebarPageProps['subscribe'];
  activeProviderId: string;
  approvalMode: string;
  initialTranscript: ChatItem[];
  initialApproval: ApprovalItem | null;
}) {
  const [messages, setMessages] = useState<ChatItem[]>(initialTranscript);
  const [prompt, setPrompt] = useState('');
  const [running, setRunning] = useState(false);
  const [streaming, setStreaming] = useState('');
  const [status, setStatus] = useState('');
  const [warning, setWarning] = useState('');
  const [error, setError] = useState('');
  const [approval, setApproval] = useState<ApprovalItem | null>(initialApproval);
  const endRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    setMessages(initialTranscript);
  }, [initialTranscript.length]);

  useEffect(() => {
    setApproval(initialApproval);
  }, [initialApproval?.id]);

  useEffect(() => {
    return subscribe(evt => {
      switch (evt.type) {
        case 'chat.warning': {
          const data = evt.payload as { message?: string };
          if (data?.message) setWarning(data.message);
          break;
        }
        case 'chat.delta': {
          const data = evt.payload as { text?: string };
          if (data?.text) setStreaming(prev => prev + data.text);
          break;
        }
        case 'chat.toolCall': {
          const data = evt.payload as { id?: string; name?: string; arguments?: string };
          setStreaming(prev => {
            if (prev) setMessages(m => [...m, { role: 'assistant', content: prev }]);
            return '';
          });
          setMessages(m => [...m, {
            role: 'tool',
            toolName: data?.name || 'tool',
            toolCallId: data?.id || null,
            content: `Running ${data?.name || 'tool'}…\n${data?.arguments || '{}'}`,
          }]);
          break;
        }
        case 'chat.toolResult': {
          const data = evt.payload as { id?: string; name?: string; result?: string };
          setMessages(m => [...m, {
            role: 'tool',
            toolName: data?.name || 'tool',
            toolCallId: data?.id || null,
            content: data?.result || '',
          }]);
          break;
        }
        case 'chat.approval':
          setApproval(evt.payload as ApprovalItem);
          setStatus('Waiting for your approval…');
          break;
        case 'chat.done': {
          const data = evt.payload as { usage?: { totalTokens?: number }; note?: string };
          setStreaming(prev => {
            if (prev) setMessages(m => [...m, { role: 'assistant', content: prev }]);
            return '';
          });
          setRunning(false);
          setApproval(null);
          setStatus(data?.note || (data?.usage?.totalTokens ? `Done (${data.usage.totalTokens} tokens).` : 'Done.'));
          break;
        }
        case 'chat.cancelled':
          setStreaming(prev => {
            if (prev) setMessages(m => [...m, { role: 'assistant', content: prev + '\n[Cancelled]' }]);
            return '';
          });
          setRunning(false);
          setApproval(null);
          setStatus('Cancelled.');
          break;
        case 'chat.error': {
          const data = evt.payload as { message?: string };
          setRunning(false);
          setApproval(null);
          setStreaming('');
          setError(data?.message || 'The AI request failed.');
          break;
        }
        case 'chat.cleared':
          setMessages([]);
          setStreaming('');
          setApproval(null);
          setStatus('');
          setWarning('');
          setError('');
          break;
      }
    });
  }, [subscribe]);

  useEffect(() => {
    endRef.current?.scrollIntoView({ behavior: 'smooth', block: 'end' });
  }, [messages.length, streaming]);

  async function send() {
    const text = prompt.trim();
    if (!text || running) return;
    setError('');
    setWarning('');
    setStatus('Thinking…');
    setStreaming('');
    setMessages(m => [...m, { role: 'user', content: text }]);
    setPrompt('');
    setRunning(true);
    try {
      await command('chatSend', { message: text, providerId: activeProviderId });
    } catch (reason) {
      setRunning(false);
      setError(reason instanceof Error ? reason.message : String(reason));
    }
  }

  async function cancel() {
    try { await command('chatCancel'); }
    catch { /* handled by event stream */ }
  }

  async function clear() {
    try { await command('chatClear'); }
    catch (reason) { setError(reason instanceof Error ? reason.message : String(reason)); }
  }

  async function respond(approved: boolean) {
    if (!approval) return;
    const id = approval.id;
    setApproval(null);
    setStatus(approved ? 'Approved. Executing…' : 'Rejected.');
    try { await command('approvalRespond', { id, approved }); }
    catch (reason) { setError(reason instanceof Error ? reason.message : String(reason)); }
  }

  return <div className="dw-stack">
    {warning && <Notice tone="warning">{warning}</Notice>}
    {error && <Notice tone="danger">{error}</Notice>}

    {approval && <Card title={`Approval required: ${approval.title}`}
      actions={<div className="dw-row">
        <Button variant="primary" onClick={() => void respond(true)}>Approve</Button>
        <Button variant="danger" onClick={() => void respond(false)}>Reject</Button>
      </div>}>
      <pre className="dw-pre">{approval.preview}</pre>
    </Card>}

    <Card title="Agent chat & tool runner"
      description={`Approval mode: ${approvalMode === 'auto' ? 'Auto-apply within workspace' : 'Review before applying'}. Can read, search, edit, and verify Studio and Marketplace files (loads AGENTS.md and SKILL.md on demand).`}
      actions={<div className="dw-row">
        {running && <Button variant="danger" onClick={() => void cancel()}>Stop / Cancel</Button>}
        <Button disabled={running} onClick={() => void clear()}>Clear chat</Button>
      </div>}>
      <div className="dw-stack">
        {messages.length === 0 && !streaming ? (
          <EmptyState icon="code" title="Start a workshop conversation"
            description="Ask the agent to inspect Studio or Marketplace code, scaffold a plugin, review diffs, or run ownership/validation checks." />
        ) : (
          <div className="dw-chat-log" role="log" aria-label="Workshop chat transcript">
            {messages.map((item, idx) => (
              <div key={idx} className={`dw-msg ${item.role === 'user' ? 'dw-msg-user' : item.role === 'tool' ? 'dw-msg-tool' : ''}`}>
                <div className="dw-msg-role">
                  {item.role === 'tool' ? <Badge tone="neutral">{item.toolName || 'Tool'}</Badge> : item.role === 'user' ? 'You' : 'Assistant'}
                </div>
                {item.content}
              </div>
            ))}
            {streaming && (
              <div className="dw-msg">
                <div className="dw-msg-role">Assistant</div>
                {streaming}
              </div>
            )}
            <div ref={endRef} />
          </div>
        )}

        {status && <StatusText live>{status}</StatusText>}

        <Field label="Message">
          <Textarea
            value={prompt}
            onChange={event => setPrompt(event.target.value)}
            onKeyDown={event => {
              if (event.key !== 'Enter' || event.shiftKey || event.ctrlKey || event.altKey || event.metaKey
                || event.nativeEvent.isComposing || event.nativeEvent.keyCode === 229) return;
              event.preventDefault();
              if (!event.repeat) void send();
            }}
            placeholder="Enter to send, Shift+Enter for a new line."
            rows={3}
          />
        </Field>
        <div className="dw-row">
          <Button variant="primary" busy={running} disabled={!prompt.trim() || running} onClick={() => void send()}>
            Send message
          </Button>
        </div>
      </div>
    </Card>
  </div>;
}
