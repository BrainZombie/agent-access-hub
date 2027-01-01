// Copyright 2026 Trevin Tindall (T-Crypt)
// SPDX-License-Identifier: Apache-2.0
// Windows-only, cooperative fork of T-Crypt/berth internal/runner/{runner,
// comfy_session,runner_windows}.go at 411c80312f20b4bfb5f619a30e503dccf0ae1d6a.
// The supervisor owns two private channels. This runner has NO process,
// signal, job, network or shell access. Unreadable and timed out never yield.
package main

import (
	"bufio"
	"fmt"
	"os"
	"time"
)

type request func(string) string

// The counters include accepted work which has not reached the queue yet.
// Never inspect the submitted graphs or the conversation.
func jobBoundary(wait *boundaryWait, call request, delay time.Duration) bool {
	for !wait.expired() {
		switch call("observe") {
		case "idle":
			return !wait.expired()
		case "busy":
			wait.note("waiting for admitted work", "busy")
		default:
			return false
		}
		time.Sleep(delay)
	}
	return false
}

// Fork of drain: seal first, park ONLY across a verified task boundary,
// measure the physical card twice, then grant. No stop ladder or fallback.
func drain(target string, wait *boundaryWait, call request, delay time.Duration) string {
	wait.note("seal", "waiting")
	if call("seal") != "ok" || !jobBoundary(wait, call, delay) {
		return "refused"
	}
	if wait.expired() || call("park") != "off" {
		return "refused"
	}
	if target == "none" {
		return "released"
	}
	stable := 0
	for !wait.expired() {
		switch call("measure") {
		case "ready":
			stable++
		case "low":
			stable = 0
		default:
			return "refused"
		}
		if stable >= 2 {
			break
		}
		time.Sleep(delay)
	}
	if stable < 2 || wait.expired() || call("load") != "ready" {
		return "refused"
	}
	if wait.expired() || call("admit") != "ok" {
		return "refused"
	}
	return "granted"
}

func main() {
	in := bufio.NewScanner(os.Stdin)
	in.Buffer(make([]byte, 128), 128)
	if !in.Scan() {
		return
	}
	var target string
	var timeout int
	if n, err := fmt.Sscan(in.Text(), &target, &timeout); err != nil || n != 2 || (target != "strata" && target != "comfy" && target != "none") || timeout < 1 || timeout > 3600 {
		fmt.Println("refused")
		return
	}
	wait := &boundaryWait{max: time.Duration(timeout) * time.Second}
	fmt.Println(drain(target, wait, func(s string) string {
		fmt.Println(s)
		if !in.Scan() {
			return "lost"
		}
		return in.Text()
	}, 500*time.Millisecond))
}
