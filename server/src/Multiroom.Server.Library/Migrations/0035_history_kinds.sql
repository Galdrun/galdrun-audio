-- The history holds more than tracks: a radio station, and from another
-- system's history an album, a stored playlist or a provider's node (a folder,
-- a playlist) played as a whole. The snapshot is that item as JSON.
ALTER TABLE play_history ADD COLUMN kind TEXT NOT NULL DEFAULT 'track';
