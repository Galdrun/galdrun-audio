---
title: Service activation
type: note
permalink: galdrun/decisions/service-activation
tags:
- server
- app
- providers
- play-store
---

# Service activation

- [decision] TIDAL and Qobuz are off until the owner activates them on the server (owner's choice, 2027-01-01): `/activation.html` or `PUT /api/v1/providers/{id}/activation {"active":true}`; the app has no switch #providers
- [decision] Each needs its application ids first: from the server config, or entered on that page (`PUT providers/{id}/setup`); entered ones win over all of that service's ids in the config, which are used again once removed (owner's choice, 2027-01-01). The API tells which are set, never the values #config
- [decision] `/activation.html` is a page of its own without menus, on the web interface's port; a button in Online services opens it, the menu has no entry (owner's choice, 2027-01-01) #gui
- [reason] Same port: another one would add a firewall rule and a setting but no protection, as the API is reachable anyway #gui
- [reason] Google Play forbids apps that use a service against its terms; this lowers the risk, does not remove it (see docs/play-store/README.md) #play-store
- [behaviour] Inactive: in no list, search or login (`unavailable`); own playlists and favourites keep their entries, which do not play #server
- [behaviour] An account linked before activation existed counts as activated and is saved so at the first start #upgrade
- [source] `Providers/ProviderActivation.cs`, `ProviderCredentials.cs`, `ProviderRegistry.cs`, `server-gui/www/activation.html`, event `provider.activationChanged` #server
- [verified] 2027-01-01: 567 server tests; page checked in a browser (phone width, English and German; saving, removing and falling back to the config with made-up ids) #test
- relates_to [[Qobuz sign-in via Qobuz OAuth page]]
- relates_to [[App demo mode]]
