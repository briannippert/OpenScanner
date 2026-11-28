INSERT INTO incident_summaries (incidentId, headline, summary, callType, status, units, timeline, omitted, callCount, updatedAt)
VALUES (@IncidentId, @Headline, @Summary, @CallType, @Status, @Units, @Timeline, @Omitted, @CallCount, @UpdatedAt)
ON CONFLICT(incidentId) DO UPDATE SET
    headline = excluded.headline, summary = excluded.summary, callType = excluded.callType,
    status = excluded.status, units = excluded.units, timeline = excluded.timeline,
    omitted = excluded.omitted, callCount = excluded.callCount, updatedAt = excluded.updatedAt
