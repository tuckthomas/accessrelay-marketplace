import { React, Button, Card, ConfirmDialog, Field, Input, Notice, Select, SelectOption, StatusText, useState, } from './host.js';
export function WorkbenchPanel({ command }) {
    const [repo, setRepo] = useState('studio');
    const [searchQuery, setSearchQuery] = useState('');
    const [filePath, setFilePath] = useState('');
    const [output, setOutput] = useState('');
    const [status, setStatus] = useState('');
    const [error, setError] = useState('');
    const [busy, setBusy] = useState('');
    const [confirmRevert, setConfirmRevert] = useState(false);
    async function run(name, action, args, format) {
        setBusy(name);
        setError('');
        setStatus(`Running ${name}…`);
        try {
            const res = await command(action, args);
            setOutput(format(res));
            setStatus(`${name} complete.`);
        }
        catch (reason) {
            setError(reason instanceof Error ? reason.message : String(reason));
            setStatus('');
        }
        finally {
            setBusy('');
        }
    }
    return React.createElement("div", { className: "dw-stack" },
        error && React.createElement(Notice, { tone: "danger" }, error),
        React.createElement(Card, { title: "Repository, Git & verification workbench", description: "Inspect files, search source code, check git status/diff, run verification suites, or trigger a local Studio rebuild." },
            React.createElement("div", { className: "dw-stack" },
                React.createElement(Field, { label: "Repository" },
                    React.createElement(Select, { value: repo, onValueChange: v => setRepo(v) },
                        React.createElement(SelectOption, { value: "studio" }, "AccessRelayStudio-Source"),
                        React.createElement(SelectOption, { value: "marketplace" }, "AccessRelayMarketplace-Source"))),
                React.createElement("div", { className: "dw-row" },
                    React.createElement(Button, { disabled: !!busy, busy: busy === 'git status', onClick: () => void run('git status', 'workbenchGitStatus', { repo }, r => r.result?.stdout || r.result?.stderr || 'Clean') }, "Git status"),
                    React.createElement(Button, { disabled: !!busy, busy: busy === 'git diff', onClick: () => void run('git diff', 'workbenchGitDiff', { repo }, r => r.result?.stdout || 'No uncommitted diff.') }, "Git diff"),
                    React.createElement(Button, { variant: "danger", disabled: !!busy, onClick: () => setConfirmRevert(true) }, "Revert changes\u2026")),
                React.createElement("div", { className: "dw-grid-2" },
                    React.createElement("div", { className: "dw-stack" },
                        React.createElement(Field, { label: "Search source files" },
                            React.createElement(Input, { value: searchQuery, onChange: e => setSearchQuery(e.target.value), placeholder: "Symbol or text" })),
                        React.createElement(Button, { disabled: !!busy || searchQuery.trim().length < 2, onClick: () => void run('search', 'workbenchSearch', { repo, query: searchQuery.trim() }, r => (r.hits ?? []).map((h) => `${h.path}:${h.line}: ${h.text}`).join('\n') || 'No matches.') }, "Search")),
                    React.createElement("div", { className: "dw-stack" },
                        React.createElement(Field, { label: "Read file (relative path)" },
                            React.createElement(Input, { value: filePath, onChange: e => setFilePath(e.target.value), placeholder: "AGENTS.md" })),
                        React.createElement(Button, { disabled: !!busy || !filePath.trim(), onClick: () => void run('read file', 'workbenchRead', { repo, path: filePath.trim() }, r => r.content || '') }, "Read file"))),
                React.createElement("div", { className: "dw-row" },
                    React.createElement(Button, { disabled: !!busy, onClick: () => void run('ownership check', 'workbenchVerify', { target: 'ownership' }, r => [r.result?.stdout, r.result?.stderr].filter(Boolean).join('\n')) }, "Check ownership"),
                    React.createElement(Button, { disabled: !!busy, onClick: () => void run('Studio verification', 'workbenchVerify', { target: 'core' }, r => [r.result?.stdout, r.result?.stderr].filter(Boolean).join('\n')) }, "Run Studio verification"),
                    React.createElement(Button, { disabled: !!busy, onClick: () => void run('DesktopUi tests', 'workbenchVerify', { target: 'ui' }, r => [r.result?.stdout, r.result?.stderr].filter(Boolean).join('\n')) }, "Run DesktopUi tests"),
                    React.createElement(Button, { variant: "primary", disabled: !!busy, onClick: () => void run('Local rebuild', 'workbenchPublishLocal', {}, r => [r.result?.stdout, r.result?.stderr].filter(Boolean).join('\n')) }, "Rebuild Studio (-Local)")),
                status && React.createElement(StatusText, { live: true }, status),
                output && React.createElement("pre", { className: "dw-pre" }, output))),
        React.createElement(ConfirmDialog, { open: confirmRevert, title: `Revert uncommitted changes in ${repo}?`, confirmLabel: "Revert changes", description: filePath.trim() ? `Reverts ${filePath.trim()} to HEAD.` : 'Runs git checkout -- . across the entire selected repository.', onClose: () => setConfirmRevert(false), onConfirm: () => {
                setConfirmRevert(false);
                void run('revert', 'workbenchRevert', { repo, path: filePath.trim() }, r => [r.result?.stdout, r.result?.stderr].filter(Boolean).join('\n') || 'Reverted.');
            } }));
}
