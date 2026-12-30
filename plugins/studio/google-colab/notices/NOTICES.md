# Google Colab ML Training Notices

License: 0BSD

This add-on runs natively on Windows inside AccessRelay Studio using the official `google-colab-cli==0.8.1` package inside a private Python 3.12 virtual environment. No WSL or Linux environment is required.

- Uses existing Google AI subscription Colab compute units only. No Google Cloud billing, purchases, trials, or paid API fallbacks are invoked.
- OAuth credentials are stored solely in Windows Credential Manager by the official CLI. No tokens or passwords are saved in add-on settings, repositories, or diagnostic logs.
- RVC voice training and text-to-speech (saved reference voices and stock voices) follow the active AI provider selected in Studio Settings (Local PC vs Google Colab GPU). Live 160 ms microphone conversion, live gameplay inference, and Xbox audio always remain local.
- Downloaded ML model candidates are quarantined, hash-checked, and published to a separate folder; they never replace active installed models automatically.
