-- The id a forgotten file's track had (its file stayed missing, or its folder
-- was removed or disabled): playlists and likes hold that id, so the file is
-- given it again when it returns. A row goes when its id is given back.
CREATE TABLE forgotten_track (
    path TEXT PRIMARY KEY,
    fingerprint TEXT,
    track_id INTEGER NOT NULL
);
CREATE INDEX forgotten_track_fingerprint ON forgotten_track (fingerprint);
