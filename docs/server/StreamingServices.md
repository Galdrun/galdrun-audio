# Tidal and Qobuz

## Tidal

The Tidal integration is **unofficial**. It is not made, endorsed or supported by
TIDAL, and it uses an interface TIDAL does not offer to third parties. It can stop
working at any time, and TIDAL's terms of service may not permit it.

- You need your own paid TIDAL subscription. Galdrun only plays what your account
  may play, and never encrypted (DRM-protected) streams.
- Galdrun ships **no** TIDAL client ID or secret; you enter your own in the server's
  config file. This project does not say how to obtain one, so please don't ask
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
- Galdrun ships **no** Qobuz app ID, secret or private key; you enter your own in
  the server's config file (`providers.qobuz.appId`, `appSecret`, `privateKey`).
  Please don't ask for or post them in issues.
- You sign in once on Qobuz's own page, opened from the server's Services page or
  the app. If that page cannot return to the server, paste the address it shows
  afterwards into the field below the button. The server keeps just Qobuz's sign-in token.
- Tracks are held only while they play, as with Tidal. Galdrun is not a downloader.
- You use it at your own risk and are responsible for following Qobuz's terms.
