CREATE TABLE IF NOT EXISTS events (
  id text PRIMARY KEY, title text NOT NULL, zone text NOT NULL, venue text NOT NULL,
  starts timestamptz NOT NULL, deadline timestamptz NOT NULL, capacity integer,
  waitlist boolean NOT NULL, question text NOT NULL, host text NOT NULL,
  first_day date NOT NULL DEFAULT current_date,
  new_venue text, new_start timestamptz, new_deadline timestamptz, cancelled boolean NOT NULL DEFAULT false
);
CREATE TABLE IF NOT EXISTS bookings (
  ticket bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
  event text NOT NULL REFERENCES events(id), account text NOT NULL,
  email text NOT NULL, answer text NOT NULL, status text NOT NULL CHECK(status IN ('confirmed','waiting')),
  UNIQUE(event,account)
);
CREATE TABLE IF NOT EXISTS messages (
  id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY, email text NOT NULL, subject text NOT NULL,
  body text NOT NULL, trace text, attempts integer NOT NULL DEFAULT 0,
  due timestamptz NOT NULL DEFAULT now(), delivered timestamptz
);
CREATE OR REPLACE VIEW schedule AS
 SELECT e.id,title,zone,coalesce(new_venue,venue) AS venue,coalesce(new_start,starts) AS starts,
 coalesce(new_deadline,deadline) AS deadline,capacity,waitlist,question,host,cancelled,
 capacity-(SELECT count(*) FROM bookings b WHERE b.event=e.id AND b.status='confirmed') AS seats
 FROM events e;
CREATE INDEX IF NOT EXISTS bookings_queue ON bookings(event,ticket) WHERE status='waiting';
CREATE INDEX IF NOT EXISTS messages_pending ON messages(due,id) WHERE delivered IS NULL;
