"""Enable the staged Marketplace check in this checkout without replacing existing hooks."""
import os
from pathlib import Path
import subprocess


def install(root: Path) -> None:
    def git(*args: str) -> str:
        return subprocess.check_output(['git', *args], cwd=root, text=True).strip()

    hooks = Path(git('rev-parse', '--path-format=absolute', '--git-path', 'hooks'))
    if hooks != Path(git('rev-parse', '--path-format=absolute', '--git-common-dir')) / 'hooks':
        raise SystemExit('Custom Git hook directory. Add python -E tools/validate.py --staged to its pre-commit hook.')
    hooks.mkdir(exist_ok=True)
    hook = hooks / 'pre-commit'
    # Git for Windows resolves the interpreter by executable name on PATH.
    interpreter = '/usr/bin/python' if os.name == 'nt' else '/usr/bin/env python3'
    script = f'''#!{interpreter}
import subprocess
import sys
sys.exit(subprocess.call([sys.executable, "-E", "tools/validate.py", "--staged"]))
'''
    if hook.is_symlink() or (hook.exists() and hook.read_bytes() != script.encode()):
        raise SystemExit(f'Existing hook preserved. Add python -E tools/validate.py --staged to {hook}.')
    if not hook.exists():
        with hook.open('x', encoding='utf-8', newline='\n') as file:
            file.write(script)
    hook.chmod(0o755)
    print(f'Enabled plugin validation in {hook}.')


if __name__ == '__main__':
    install(Path(__file__).resolve().parents[1])
