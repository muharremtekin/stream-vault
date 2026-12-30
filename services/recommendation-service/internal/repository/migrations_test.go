package repository

import (
	"strings"
	"testing"
)

// The service does not start if a migration has no Up section.
func TestExtractUpSection_EveryMigration_ReturnsSQL(t *testing.T) {
	entries, err := migrationFiles.ReadDir("migrations")
	if err != nil {
		t.Fatalf("reading migrations: %v", err)
	}

	for _, e := range entries {
		content, err := migrationFiles.ReadFile("migrations/" + e.Name())
		if err != nil {
			t.Fatalf("reading %s: %v", e.Name(), err)
		}
		if extractUpSection(string(content)) == "" || !strings.Contains(string(content), "-- Down") {
			t.Errorf("%s needs -- Up and -- Down sections", e.Name())
		}
	}
}

func TestExtractUpSection_WatchCompletionFix_OnlyUpdatesUnratedViews(t *testing.T) {
	content, err := migrationFiles.ReadFile("migrations/005_fix_watch_completion.sql")
	if err != nil {
		t.Fatalf("reading migration: %v", err)
	}

	sql := extractUpSection(string(content))
	for _, want := range []string{
		"SET interaction_type = 'complete', completion_pct = 100",
		"WHERE interaction_type = 'view' AND completion_pct = 0 AND rating IS NULL;",
	} {
		if !strings.Contains(sql, want) {
			t.Errorf("up section misses %q", want)
		}
	}
}
