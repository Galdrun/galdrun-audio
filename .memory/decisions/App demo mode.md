---
title: App demo mode
type: note
permalink: galdrun/decisions/app-demo-mode
tags:
- app
- play-store
---

# App demo mode

- [decision] Without a server the app offers a demo: a made-up home, invented music and covers, no sound, nothing saved (owner approved, 2027-01-01) #app
- [reason] Google's reviewers must reach every part, and a server must not be put on the Internet #play-store
- [design] `DemoServer.cs` is an `HttpMessageHandler` behind the normal `MultiroomClient`, so pages need no demo code; what needs a real server is refused with `Demo.NotAvailable` #architecture
- [decision] No TIDAL or Qobuz in the demo; the review notes in docs/play-store/README.md do not name them (owner's choice), only that services added on a server are not in the demo #play-store
- [gotcha] Tests must build the view with `new MainView(model, …)`; with only `DataContext = model` Now Playing, Queue and Zone Setup never open #test
- [source] `mobile-gui/src/Multiroom.App/DemoServer.cs`, `DemoMusic.cs`, `tests/Multiroom.App.Tests/DemoTests.cs`; base revision 700edca, uncommitted #app
- relates_to [[Service activation]]
