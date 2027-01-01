// Copyright 2026 Trevin Tindall (T-Crypt)
// SPDX-License-Identifier: Apache-2.0
// Agent Access Hub fork of T-Crypt/berth internal/runner/runner.go
// 411c80312f20b4bfb5f619a30e503dccf0ae1d6a. The only ceiling outcome is refusal.
package main

import (
	"sync"
	"time"
)

// drainCeiling is a drain's boundary ceiling, shared by the drain that
// started it, the boundary waits it runs, and a later OpDrain that
// tightens it. max 0 means no ceiling; why names the waiter for the line
// that says the ceiling ended the wait. changed is closed on every
// tighten, so a front's Sleep wakes and reads the new limit.
type drainCeiling struct {
	mu      sync.Mutex
	max     time.Duration
	why     string
	changed chan struct{}
}

func newDrainCeiling(max time.Duration, why string) *drainCeiling {
	return &drainCeiling{max: max, why: why, changed: make(chan struct{})}
}

// tighten lowers the ceiling. A ceiling that is absent or already tighter
// is left alone.
func (c *drainCeiling) tighten(max time.Duration, why string) {
	if max <= 0 {
		return
	}
	c.mu.Lock()
	if c.max > 0 && c.max <= max {
		c.mu.Unlock()
		return
	}
	c.max, c.why = max, why
	close(c.changed)
	c.changed = make(chan struct{})
	c.mu.Unlock()
}

func (c *drainCeiling) get() (time.Duration, string) {
	c.mu.Lock()
	defer c.mu.Unlock()
	return c.max, c.why
}

// Changed is closed when the ceiling tightens.
func (c *drainCeiling) Changed() <-chan struct{} {
	c.mu.Lock()
	defer c.mu.Unlock()
	return c.changed
}

// Limit is the ceiling, 0 for none; it satisfies front.Ceiling.
func (c *drainCeiling) Limit() time.Duration {
	max, _ := c.get()
	return max
}

// boundaryWait tracks a drain boundary that has to wait (a processing
// slot, a running ComfyUI job, an unreadable queue): when the wait
// started and what its reads showed. It ends
// the wait when a max has elapsed.
type boundaryWait struct {
	max      time.Duration // drain_max; 0 = wait as long as it takes
	ceiling  *drainCeiling // the broker's ceiling, read again on every tick; nil = none
	because  string        // the ceiling's waiter, when none is given at the call
	start    time.Time     // zero until the first note
	last     time.Time     // when the last progress line was printed
	progress string        // what the last read showed, in a progress line
	stop     string        // ...and in the line that ends the wait
}

// waitMax is the shorter of drain_max and the ceiling, read at the time it
// is called so a ceiling that tightened during the wait applies from the
// wait's start. why is the ceiling's waiter, empty for a drain_max end.
func (w *boundaryWait) waitMax() (time.Duration, string, bool) {
	return boundaryMax(w.max, w.ceiling, w.because)
}

// boundaryMax is the shorter of a drain's own max and its shared ceiling.
// ok is false when neither bounds the wait.
func boundaryMax(max time.Duration, ceiling *drainCeiling, because string) (time.Duration, string, bool) {
	why := ""
	if ceiling != nil {
		if m, y := ceiling.get(); m > 0 && (max <= 0 || m < max) {
			max, why = m, y
		}
	}
	if max <= 0 {
		return 0, "", false
	}
	if why == "" {
		why = because
	}
	return max, why, true
}

// note remembers what the boundary shows and starts the wait clock on
// the first note.
func (w *boundaryWait) note(progress, stop string) {
	if w.start.IsZero() {
		w.start = time.Now()
		w.last = w.start
	}
	w.progress, w.stop = progress, stop
}

// Timeout always refuses. The caller cannot continue to a stop ladder.
func (w *boundaryWait) expired() bool {
	max, _, limited := w.waitMax()
	return limited && !w.start.IsZero() && time.Since(w.start) >= max
}
