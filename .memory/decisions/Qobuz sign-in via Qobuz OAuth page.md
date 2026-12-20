---
title: Qobuz sign-in via Qobuz OAuth page
type: note
permalink: galdrun/decisions/qobuz-sign-in-via-qobuz-oauth-page
tags:
- qobuz
- server
- auth
---

# Qobuz sign-in via Qobuz OAuth page

- [finding] 2026-12-20: Qobuz `user/login` with email + MD5 password answers 401 "User authentication is required" for any account; the web player (play.qobuz.com 8.4) signs in by OAuth only #qobuz
- [protocol] Browser -> `https://www.qobuz.com/signin/oauth?ext_app_id=<appId>&redirect_url=<url>`; Qobuz returns to redirect with `?code_autorisation=`; `GET api.json/0.2/oauth/callback?code&private_key` -> `{token,user_id}`; then `POST user/login?extra=partner` with `X-User-Auth-Token` -> user + user_auth_token
- [decision] Server: `POST providers/qobuz/login {redirectUri?}` starts (single-use `state` appended to redirect, 10 min); `GET providers/qobuz/login/callback` (no bearer, state authorises, exempt in `IsLoginCallback`); `POST providers/qobuz/login/complete {code}` takes pasted address or code (fallback if Qobuz won't redirect to a LAN address)
- [config] New optional `providers.qobuz.privateKey` (bundle constant); missing -> sign-in refused by name, server still starts
- [ui] server-gui Services and mobile Providers: "Sign in with Qobuz" button + paste field; mobile shows server's refusal text for Qobuz (generic 400 text hid it)
- [source] server/src/Multiroom.Server.Providers/Qobuz/QobuzSession.cs, server/src/Multiroom.Server.Web/Api/ApiEndpoint.Qobuz.cs, tests QobuzTests/ApiTests.Qobuz/FakeQobuz
- [open] Whether Qobuz honours a non-qobuz.com redirect_url after real sign-in is unverified
