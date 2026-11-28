-- Migration 017: project books.
-- What she did on a piece of work, and what she thought while doing it.
-- Not private journals (migration 006/010/012) and not research subjects (migration 011).

PRAGMA foreign_keys = ON;

CREATE TABLE IF NOT EXISTS victoria_project_books (
    id          INTEGER     PRIMARY KEY AUTOINCREMENT,
    slug        TEXT        NOT NULL UNIQUE,
    title       TEXT        NOT NULL,
    summary     TEXT        NOT NULL DEFAULT '',
    created_at  TEXT        NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
    updated_at  TEXT        NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
    CONSTRAINT project_book_title_nonempty CHECK (length(trim(title)) > 0),
    CONSTRAINT project_book_slug_nonempty CHECK (length(trim(slug)) > 0)
);

CREATE TABLE IF NOT EXISTS victoria_project_entries (
    id          INTEGER     PRIMARY KEY AUTOINCREMENT,
    book_id     INTEGER     NOT NULL
                REFERENCES victoria_project_books (id) ON DELETE CASCADE,
    task_label  TEXT        NOT NULL DEFAULT '',
    body        TEXT        NOT NULL,
    tools       TEXT        NOT NULL DEFAULT '',
    created_at  TEXT        NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
    CONSTRAINT project_entry_body_nonempty CHECK (length(trim(body)) > 0)
);

CREATE INDEX IF NOT EXISTS idx_project_books_updated
    ON victoria_project_books (updated_at DESC, id DESC);

CREATE INDEX IF NOT EXISTS idx_project_entries_book_created
    ON victoria_project_entries (book_id, created_at DESC, id DESC);

INSERT OR IGNORE INTO schema_migrations (version, name) VALUES ('017', 'victoria_project_books');
