# Tidal and Qobuz

## Service activation

Both are switched off until you activate them on a page of its own, without the
web interface's menus:

1. Open `http://<server>:4723/activation.html` (the web interface's address and
   port), or press **Service activation** under **Online services**.
2. Enter the service's IDs and press **Save**. Saved values are never shown again;
   leave a field empty to keep it. IDs entered here take priority over the
   server's config file: only they are then used for that service. The file
   itself is not changed.
3. Switch the service to **Active**. It now appears in the library and the app, and
   you can sign in to your account under **Online services** or in the app.

**Remove IDs** takes them off the server again; IDs in the config file are then
used again. Programs can activate a service
with `PUT /api/v1/providers/tidal/activation` (or `qobuz`) and the body
`{"active": true}`. Until then neither appears in the
library or the app, and no account can be signed in. An account that was already
signed in before this setting existed stays active.

## Tidal

The Tidal integration is **unofficial**. It is not made, endorsed or supported by
TIDAL, and it uses an interface TIDAL does not offer to third parties. It can stop
working at any time, and TIDAL's terms of service may not permit it.

- You need your own paid TIDAL subscription. Galdrun only plays what your account
  may play, and never encrypted (DRM-protected) streams.
- Galdrun ships **no** TIDAL client ID or secret; you enter your own on
  `/activation.html`, which wins, or in the server's config file. This project does not say how to obtain one, so please don't ask
  for or post them in issues.
- Tracks are cached only while the server runs, to play them seekable, and
  deleted when it stops. Galdrun is not a downloader.
- You use it at your own risk and are responsible for following TIDAL's terms.

## Qobuz

The Qobuz integration is **unofficial** in the same way as the Tidal one: it is
not made, endorsed or supported by Qobuz, uses an interface Qobuz does not offer
to third parties, can stop working at any time, and Qobuz's terms may not permit it.

- You need your own paid Qobuz streaming subscription; tracks your account may
  only preview are not played.
- Galdrun ships **no** Qobuz app ID, secret or private key; you enter your own on
  `/activation.html`, which wins, or in the server's config file (`providers.qobuz.appId`, `appSecret`, `privateKey`).
  Please don't ask for or post them in issues.
- You sign in once on Qobuz's own page, opened from the server's Services page or
  the app. If that page cannot return to the server, paste the address it shows
  afterwards into the field below the button. The server keeps just Qobuz's sign-in token.
- Tracks are held only while they play, as with Tidal. Galdrun is not a downloader.
- You use it at your own risk and are responsible for following Qobuz's terms.
