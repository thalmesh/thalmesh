/// Whether `interval` ms have passed since `last`, either way round: a `last` that lies a whole interval in the
/// future means the clock was set back, and waiting for the clock to catch up could take as long as that.
func hasElapsed(_ interval: Int64, since last: Int64, now: Int64) -> Bool {
    (now - last).magnitude >= interval.magnitude
}
