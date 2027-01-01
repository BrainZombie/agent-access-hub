// SPDX-License-Identifier: Apache-2.0
package main

import (
	"strings"
	"testing"
	"time"
)

func TestNeverEscalate(t *testing.T) {
	cases := []struct{ in, result, want string }{
		{"ok busy busy idle off ready low ready ready ready ok", "granted", "seal observe observe observe park measure measure measure measure load admit"},
		{"ok busy unknown", "refused", "seal observe observe"},
		{"ok busy cancel", "refused", "seal observe observe"},
		{"ok idle busy", "refused", "seal observe park"},
		{"ok idle off ready lost", "refused", "seal observe park measure measure"},
		{"ok idle off ready ready failed", "refused", "seal observe park measure measure load"},
		{"unknown", "refused", "seal"},
	}
	for _, c := range cases {
		var ops []string
		in := strings.Fields(c.in)
		got := drain("comfy", &boundaryWait{max: time.Second}, func(s string) string {
			ops = append(ops, s)
			if len(in) == 0 {
				return "unexpected"
			}
			v := in[0]
			in = in[1:]
			return v
		}, 0)
		if got != c.result || strings.Join(ops, " ") != c.want {
			t.Fatal(c, ops, got)
		}
	}
}
func TestTighterDeadlineNeverParks(t *testing.T) {
	c := newDrainCeiling(time.Minute, "waiter")
	w := &boundaryWait{max: time.Hour, ceiling: c}
	if drain("strata", w, func(op string) string {
		if op == "seal" {
			return "ok"
		}
		if op != "observe" {
			t.Fatal(op)
		}
		c.tighten(time.Nanosecond, "new")
		time.Sleep(time.Millisecond)
		return "idle"
	}, 0) != "refused" {
		t.Fatal("timeout granted")
	}
}
