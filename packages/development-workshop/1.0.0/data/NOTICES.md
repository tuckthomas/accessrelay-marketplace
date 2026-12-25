# Development Workshop Notices

License: 0BSD

This plugin runs with the user's Windows permissions inside AccessRelay Studio.
All file edits and command executions are scoped to the configured workspace roots (`AccessRelayStudio-Source` and `AccessRelayMarketplace-Source`).
API keys are never stored inside plugin settings or repositories; they are managed exclusively by Studio's Windows DPAPI secret store.
