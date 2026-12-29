import ThalmeshIdentity

/// The app's one epoch key, for opening what is sealed to it.
struct OneEpochKey: EpochKeyProvider {
    let key: EpochKey

    func epochKey(id: KeyID) -> EpochKey? {
        id == key.id ? key : nil
    }
}
