---
title: Server bug review 2026-12-24
type: note
permalink: galdrun/findings/server-bug-review-2026-12-24
---

# Server bug review 2026-12-24

Reviewed at `a7f49bd`; 11 findings (S1-S11), details in the local, git-ignored `BugFindingsServer.md`. S1-S4 (P1), S7 and S10 fixed on top of it, uncommitted at time of writing; S5, S6, S8, S9, S11 open.

- [decision] S7/S10: a queue that played to its end is stopped in the core too, and its last item stays current at its start (`ZoneSession.EndedAsync`), so Play repeats it; tracks added then become current. `QueueState.PlayedOut` (not in the API) tells it from a caller's stop, for `BookPositions` (finished) and `TimedPlays` (no resume place)

- [fixed] S1: every body read of a stream piece has an idle timeout (`StreamWindow.IdleTimeout`, 10 s); HttpClient's timeout ends with the headers
- [fixed] S2: a new room gets volume 0.5 at its first `room.connected` (reconnect false, no zone, nothing stored), before `CoreModel` shows it to `ZoneKeeper` (`CoreLink.OnEvent`, `DesiredState.RememberRoom`)
- [fixed] S3: a file that cannot be read (IOException, UnauthorizedAccessException) is not stored and is read again next pass; a failed probe keeps the existing track row and id (`LibraryIndexer`, `LibraryWriter.Store`)
- [decision] S4: a library folder that had audio files and now has none is Unreachable, not emptied. A folder emptied on purpose must be removed or disabled to forget its tracks
- [fact] Track id = SQLite AUTOINCREMENT `track.id`, not derived from the file. It follows a moved file by fingerprint (`<size>:<sha256 of first 64 KiB>`) and outlives a deleted row (file purged, folder removed or disabled) in table `forgotten_track` (migration 0034, path + fingerprint + id): `LibraryWriter.Recall` gives it back by fingerprint, then by path
- [fixed] A backup restored onto another library database pointed local entries at wrong tracks (reproduced); see [[System backup export and import]]
- [gotcha] FakeCore's `status` is static: a test that connects a new room gets a resync that resets the model. Use `"reconnect":true` when the test is not about new rooms
- [fixed] Follow-up to S7 (2026-12-24, uncommitted): with the zone stopped at its end, every other replay was silent and the room "degraded". The next stream continued the old one without a jump, so when its packets overtook `DISCARD_STREAM` the client dropped them for 5 s ("the stream discarded ... did not end within 5000 ms"). Core: the first source after a stop starts one packet later (`Zone::afterStop_`), and a stop is never scheduled past the end of the audio (`StartScheduler::stop`). No client update needed
- [decision] Underruns count towards "degraded" only where the core zone was playing (state and transport) at this status and the one before (`CoreModel.HealthOf`; rooms report late): a room runs dry at the end of every queue
- [gotcha] FakeCore cannot show such faults: check stop/play changes with a real core and client, replaying a short track several times
