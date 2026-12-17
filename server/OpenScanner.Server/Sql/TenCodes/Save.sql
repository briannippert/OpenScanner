INSERT INTO ten_code_overrides (state, code, meaning, hidden)
VALUES (@State, @Code, @Meaning, @Hidden)
ON CONFLICT(state, code) DO UPDATE SET meaning = excluded.meaning, hidden = excluded.hidden
