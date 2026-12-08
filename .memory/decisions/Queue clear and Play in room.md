---
title: Queue clear and Play in room
type: note
permalink: galdrun/decisions/queue-clear-and-play-in-room
---

- [decision] Queue Clear is one request: POST /api/v1/zones/{zone}/queue/clear {keepCurrent} (IQueueEngine.ClearAsync → ZoneSession.ClearAsync). keepCurrent keeps the current item plus anything in _opened (it plays on); false = ReplaceAsync([]), so the zone stops. Before this, the mobile app sent one DELETE per row, which was slow. #queue
- [decision] Mobile setting ClearStopsPlaying (Preferences, default off): when it is on, Clear also removes the playing track. #mobile
- [decision] Mobile "Play in room" always replaces the queue (stop, new queue, play) and ignores PlayNowKeepsQueue. "Play now" still follows that setting. #mobile
- [source] server/src/Multiroom.Server.Playback/ZoneSession.cs, mobile-gui/src/Multiroom.App/PlaybackViewModel.cs, HomeViewModel.cs; docs/agents/mobile-gui.md
- [decision] The same endpoint with {items: [ids]} removes only those items in one step (IQueueEngine.RemoveAsync(zone, ids) → ZoneSession.RemoveAsync(ids)). It skips unknown ids; it rejects an empty list and items combined with keepCurrent. Opened items among them go through the single RemoveAsync, so playback moves on. The mobile Edit "Delete (N)" uses it. #queue
- [fix] The wake tests that timed out under the full suite were a real race in QueueEngine.HandleAsync. The "all rooms asleep → pause" rule checked _wakeRetries outside the session gate. A sleep or disconnect event handled while a play held the gate then paused the play that had just started. Both conditions are now checked again inside RunAsync. #queue #tests
- [fix] FakeNas.Stop retries once on a NullReferenceException from SMBLibrary's ReleaseAllConnections, a race in the library during shutdown that only shows in tests. #tests
