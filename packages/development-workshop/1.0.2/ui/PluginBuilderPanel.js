import { React, Badge, Button, Card, Field, Input, Notice, Select, SelectOption, StatusText, useEffect, useState, } from './host.js';
export function PluginBuilderPanel({ command, subscribe, plugins, onPluginsChanged, }) {
    const [selectedId, setSelectedId] = useState(plugins[0]?.id ?? '');
    const [newId, setNewId] = useState('');
    const [newName, setNewName] = useState('');
    const [newGameTag, setNewGameTag] = useState('');
    const [running, setRunning] = useState(false);
    const [output, setOutput] = useState('');
    const [status, setStatus] = useState('');
    const [error, setError] = useState('');
    useEffect(() => {
        if (!selectedId && plugins.length > 0)
            setSelectedId(plugins[0].id);
    }, [plugins, selectedId]);
    useEffect(() => {
        return subscribe(evt => {
            if (evt.type === 'job.output') {
                const data = evt.payload;
                if (data?.line)
                    setOutput(prev => (prev ? prev + '\n' : '') + data.line);
            }
        });
    }, [subscribe]);
    async function runAction(label, action, args) {
        setError('');
        setOutput('');
        setStatus(`Running ${label}…`);
        setRunning(true);
        try {
            const res = await command(action, args);
            if (Array.isArray(res?.plugins))
                onPluginsChanged(res.plugins);
            if (res?.result) {
                setOutput(prev => prev || [res.result.stdout, res.result.stderr].filter(Boolean).join('\n'));
                setStatus(res.result.exitCode === 0 ? `${label} succeeded.` : `${label} exited with code ${res.result.exitCode}.`);
            }
            else if (res?.ui || res?.core || res?.vitest) {
                const summary = [
                    res.ui ? `UI: exit ${res.ui.exitCode}` : '',
                    res.core ? `Core tests: exit ${res.core.exitCode}` : '',
                    res.vitest ? `Vitest: exit ${res.vitest.exitCode}` : '',
                ].filter(Boolean).join(' · ');
                setStatus(summary);
            }
            else {
                setStatus(`${label} complete.`);
            }
        }
        catch (reason) {
            setError(reason instanceof Error ? reason.message : String(reason));
            setStatus('');
        }
        finally {
            setRunning(false);
        }
    }
    return React.createElement("div", { className: "dw-stack" },
        error && React.createElement(Notice, { tone: "danger" }, error),
        React.createElement(Card, { title: "Build, verify, package & install plugin", description: "Runs build-ui.mjs, PluginVerification, Vitest, package_plugin.py, validate.py, and update-local-plugins.py sequentially.", actions: running ? React.createElement(Button, { variant: "danger", onClick: () => void command('jobCancel') }, "Cancel job") : undefined },
            React.createElement("div", { className: "dw-stack" },
                React.createElement(Field, { label: "Target plugin" },
                    React.createElement(Select, { value: selectedId, onValueChange: setSelectedId }, plugins.map(p => React.createElement(SelectOption, { key: p.id, value: p.id }, `${p.name} (${p.id})`)))),
                React.createElement("div", { className: "dw-row" },
                    React.createElement(Button, { variant: "primary", disabled: !selectedId || running, busy: running, onClick: () => void runAction('Build & verify', 'pluginBuildVerify', { id: selectedId }) }, "Build & verify"),
                    React.createElement(Button, { disabled: !selectedId || running, onClick: () => void runAction('Package plugin', 'pluginPackage', { id: selectedId, artifactsOnly: true }) }, "Package (artifacts)"),
                    React.createElement(Button, { disabled: running, onClick: () => void runAction('Validate catalog', 'pluginValidate') }, "Validate catalog"),
                    React.createElement(Button, { disabled: !selectedId || running, onClick: () => void runAction('Install locally', 'pluginInstallLocal', { id: selectedId }) }, "Install locally"),
                    status && React.createElement(Badge, { tone: running ? 'warning' : 'neutral' }, status)),
                status && React.createElement(StatusText, { live: true }, status),
                output && React.createElement("pre", { className: "dw-pre" }, output))),
        React.createElement(Card, { title: "Scaffold new vision plugin", description: "Creates a new plugin from templates/vision-plugin/ via tools/new_plugin.py." },
            React.createElement("div", { className: "dw-stack" },
                React.createElement("div", { className: "dw-grid-3" },
                    React.createElement(Field, { label: "Plugin ID" },
                        React.createElement(Input, { value: newId, onChange: e => setNewId(e.target.value), placeholder: "my-game-helper" })),
                    React.createElement(Field, { label: "Display name" },
                        React.createElement(Input, { value: newName, onChange: e => setNewName(e.target.value), placeholder: "My Game Helper" })),
                    React.createElement(Field, { label: "Game tag" },
                        React.createElement(Input, { value: newGameTag, onChange: e => setNewGameTag(e.target.value), placeholder: "my-game" }))),
                React.createElement("div", { className: "dw-row" },
                    React.createElement(Button, { variant: "primary", disabled: running || !newId.trim() || !newName.trim() || !newGameTag.trim(), onClick: () => void runAction('Scaffold plugin', 'pluginScaffold', { id: newId.trim(), name: newName.trim(), gameTag: newGameTag.trim() }) }, "Scaffold plugin")))));
}
