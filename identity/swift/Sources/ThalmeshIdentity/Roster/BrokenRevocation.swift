/// The rule of V2-V4 (SPEC 2.1) that a revocation record breaks, and why.
struct BrokenRevocation: Error {
    let rule: String
    let reason: String
}
