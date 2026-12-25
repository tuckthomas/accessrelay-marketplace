import { React, Badge, Button, Card, EmptyState, Field, Input, Notice, Select, SelectOption, StatusText, useEffect, useState, } from './host.js';
export function VisionTrainingPanel({ command, subscribe, }) {
    const [workflows, setWorkflows] = useState([]);
    const [selected, setSelected] = useState('');
    const [extraArgs, setExtraArgs] = useState('');
    const [running, setRunning] = useState(false);
    const [output, setOutput] = useState('');
    const [status, setStatus] = useState('');
    const [error, setError] = useState('');
    async function discover() {
        setError('');
        try {
            const res = await command('visionDiscover');
            const list = res?.workflows ?? [];
            setWorkflows(list);
            if (list.length > 0 && !selected)
                setSelected(list[0].path);
        }
        catch (reason) {
            setError(reason instanceof Error ? reason.message : String(reason));
        }
    }
    useEffect(() => { void discover(); }, []);
    useEffect(() => {
        return subscribe(evt => {
            if (evt.type === 'job.output') {
                const data = evt.payload;
                if (data?.jobId?.startsWith('vision-') && data.line) {
                    setOutput(prev => (prev ? prev + '\n' : '') + data.line);
                }
            }
            if (evt.type === 'job.done') {
                const data = evt.payload;
                if (data?.jobId?.startsWith('vision-')) {
                    setRunning(false);
                    setStatus(data.cancelled ? 'Workflow cancelled.' : `Finished with exit code ${data.exitCode ?? 0}.`);
                }
            }
        });
    }, [subscribe]);
    async function launch() {
        if (!selected || running)
            return;
        setError('');
        setOutput('');
        setStatus('Running vision workflow…');
        setRunning(true);
        try {
            const res = await command('visionRun', { scriptPath: selected, args: extraArgs });
            if (res?.result) {
                setOutput(prev => prev || [res.result.stdout, res.result.stderr].filter(Boolean).join('\n'));
                setStatus(res.result.cancelled ? 'Cancelled.' : `Exited with code ${res.result.exitCode}.`);
            }
        }
        catch (reason) {
            setError(reason instanceof Error ? reason.message : String(reason));
        }
        finally {
            setRunning(false);
        }
    }
    return React.createElement(Card, { title: "Vision model training", description: "Discover and run offline vision dataset auditing, training, evaluation, and experiment scripts inside your Marketplace workspace.", actions: React.createElement("div", { className: "dw-row" },
            React.createElement(Button, { disabled: running, onClick: () => void discover() }, "Refresh scripts"),
            running && React.createElement(Button, { variant: "danger", onClick: () => void command('jobCancel') }, "Cancel job")) },
        React.createElement("div", { className: "dw-stack" },
            error && React.createElement(Notice, { tone: "danger" }, error),
            workflows.length === 0 ? (React.createElement(EmptyState, { icon: "camera", title: "No vision training scripts discovered", description: "Verify your Marketplace workspace path in the Setup tab to scan plugins for Audit, Train, Evaluate, and Experiment scripts." })) : React.createElement(React.Fragment, null,
                React.createElement(Field, { label: "Workflow script" },
                    React.createElement(Select, { value: selected, onValueChange: setSelected }, workflows.map(w => React.createElement(SelectOption, { key: w.path, value: w.path }, `${w.plugin} / ${w.name}`)))),
                React.createElement(Field, { label: "Arguments (optional)", hint: "Example: --help or --dataset <path>" },
                    React.createElement(Input, { value: extraArgs, onChange: event => setExtraArgs(event.target.value), placeholder: "--help" })),
                React.createElement("div", { className: "dw-row" },
                    React.createElement(Button, { variant: "primary", busy: running, disabled: !selected || running, onClick: () => void launch() }, "Run workflow"),
                    status && React.createElement(Badge, { tone: running ? 'warning' : 'neutral' }, status))),
            status && React.createElement(StatusText, { live: true }, status),
            output && React.createElement("pre", { className: "dw-pre" }, output)));
}
