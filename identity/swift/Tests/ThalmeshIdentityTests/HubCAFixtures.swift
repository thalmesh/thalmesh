import Foundation

/// Throwaway public certificates (no keys) for the hub CA checks, made with openssl on the named curve P-256
/// (Go's parser refuses explicit curve parameters): a CA (basicConstraints CA:TRUE), a leaf (CA:FALSE) and one
/// without basicConstraints.
enum HubCAFixtures {
    static let ca = """
        -----BEGIN CERTIFICATE-----
        MIIBODCB3qADAgECAgkA8O4nr88fu+AwCgYIKoZIzj0EAwIwFjEUMBIGA1UEAwwL
        dGVzdCBodWIgQ0EwIBcNMjYxMjI5MTE1ODU3WhgPMjEyNjEyMDUxMTU4NTdaMBYx
        FDASBgNVBAMMC3Rlc3QgaHViIENBMFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE
        EkYaL1cJB3oucuIF6k45xCGIkB8PjFAEqoPuEV5hhkLISM1OQoUBjTfD36ZJKgU8
        dRB9+2oocIdFwk60OByPIqMTMBEwDwYDVR0TAQH/BAUwAwEB/zAKBggqhkjOPQQD
        AgNJADBGAiEA1cTfkhNt1E7tCbVceMkzdzZVfl9qqw06UBK80lGAb54CIQDbCq04
        r0WqtIMOH969vOiViDcMH0n9+EZ3gAcXS8InuQ==
        -----END CERTIFICATE-----
        """

    static let leaf = """
        -----BEGIN CERTIFICATE-----
        MIIBLzCB16ADAgECAgkA887XjTW0fMswCgYIKoZIzj0EAwIwFDESMBAGA1UEAwwJ
        dGVzdCBsZWFmMCAXDTI2MTIyOTExNTg1N1oYDzIxMjYxMjA1MTE1ODU3WjAUMRIw
        EAYDVQQDDAl0ZXN0IGxlYWYwWTATBgcqhkjOPQIBBggqhkjOPQMBBwNCAAQSRhov
        VwkHei5y4gXqTjnEIYiQHw+MUASqg+4RXmGGQshIzU5ChQGNN8PfpkkqBTx1EH37
        aihwh0XCTrQ4HI8ioxAwDjAMBgNVHRMBAf8EAjAAMAoGCCqGSM49BAMCA0cAMEQC
        IBT+E6H3p5ozDv1gGnnWVJ5KfAuTuXk50IitFIzU2Ma+AiBlIApSeQKfli10vQz8
        GH6QhClFZPH2RJg/JeqbXKziRg==
        -----END CERTIFICATE-----
        """

    static let noConstraints = """
        -----BEGIN CERTIFICATE-----
        MIIBIzCBygIJALjjq60z1teDMAoGCCqGSM49BAMCMBkxFzAVBgNVBAMMDm5vIGNv
        bnN0cmFpbnRzMCAXDTI2MTIyOTExNTg1N1oYDzIxMjYxMjA1MTE1ODU3WjAZMRcw
        FQYDVQQDDA5ubyBjb25zdHJhaW50czBZMBMGByqGSM49AgEGCCqGSM49AwEHA0IA
        BBJGGi9XCQd6LnLiBepOOcQhiJAfD4xQBKqD7hFeYYZCyEjNTkKFAY03w9+mSSoF
        PHUQfftqKHCHRcJOtDgcjyIwCgYIKoZIzj0EAwIDSAAwRQIhAP1a766BDBfLL91w
        J2G2iTdf6ZyeK0UX6GZE7swnsMsQAiB4UH4Wv56no9yfEvYBw76Qvb2ynYrlSbL/
        jhwEum/5LQ==
        -----END CERTIFICATE-----
        """

    /// Crafted: basicConstraints twice (CA:TRUE then CA:FALSE, and the other way round), and a version 1
    /// certificate that still carries an extensions block with CA:TRUE. They use explicit curve parameters, so Go's
    /// parser refuses them before it looks at the structure; here they test the Swift structure checks.
    static let duplicateTrueFalse = """
        -----BEGIN CERTIFICATE-----
        MIICPDCCAeOgAwIBAgIJANwpXC96svEoMAoGCCqGSM49BAMCMBYxFDASBgNVBAMM
        C3Rlc3QgaHViIENBMCAXDTI2MTIyOTExNDU1N1oYDzIxMjYxMjA1MTE0NTU3WjAW
        MRQwEgYDVQQDDAt0ZXN0IGh1YiBDQTCCAUswggEDBgcqhkjOPQIBMIH3AgEBMCwG
        ByqGSM49AQECIQD/////AAAAAQAAAAAAAAAAAAAAAP///////////////zBbBCD/
        ////AAAAAQAAAAAAAAAAAAAAAP///////////////AQgWsY12Ko6k+ez671VdpiG
        vGUdBrDMU7D2O848PifSYEsDFQDEnTYIhucEk2pmeOETnSa3gZ9+kARBBGsX0fLh
        LEJH+Lzm5WOkQPJ3A32BLeszoPShOUXYmMKWT+NC4v4af5uO5+tKfA+eFivOM1dr
        MV7Oy7ZAaDe/UfUCIQD/////AAAAAP//////////vOb6racXnoTzucrC/GMlUQIB
        AQNCAATC1cFrs2q6KVcP2hJp51N2SLYonTFYGd2oq9nvXweNtoNmS3Hc3HRXlk78
        bwFvlF+2ki/cMSkdr5X4VJ5ywENNoyQwIjAPBgNVHRMBAf8EBTADAQEAMA8GA1Ud
        EwEB/wQFMAMBAf8wCgYIKoZIzj0EAwIDRwAwRAIgQAjPhXVHSiBZr1lOOJZ/+H7U
        zvkWkeArx6Ci9mpwfKkCIFLREl7KCmVy1pjr54LgNrQwmh8FnuvLPA1hkR1N5T39
        -----END CERTIFICATE-----
        """

    static let duplicateFalseTrue = """
        -----BEGIN CERTIFICATE-----
        MIICPDCCAeOgAwIBAgIJANwpXC96svEoMAoGCCqGSM49BAMCMBYxFDASBgNVBAMM
        C3Rlc3QgaHViIENBMCAXDTI2MTIyOTExNDU1N1oYDzIxMjYxMjA1MTE0NTU3WjAW
        MRQwEgYDVQQDDAt0ZXN0IGh1YiBDQTCCAUswggEDBgcqhkjOPQIBMIH3AgEBMCwG
        ByqGSM49AQECIQD/////AAAAAQAAAAAAAAAAAAAAAP///////////////zBbBCD/
        ////AAAAAQAAAAAAAAAAAAAAAP///////////////AQgWsY12Ko6k+ez671VdpiG
        vGUdBrDMU7D2O848PifSYEsDFQDEnTYIhucEk2pmeOETnSa3gZ9+kARBBGsX0fLh
        LEJH+Lzm5WOkQPJ3A32BLeszoPShOUXYmMKWT+NC4v4af5uO5+tKfA+eFivOM1dr
        MV7Oy7ZAaDe/UfUCIQD/////AAAAAP//////////vOb6racXnoTzucrC/GMlUQIB
        AQNCAATC1cFrs2q6KVcP2hJp51N2SLYonTFYGd2oq9nvXweNtoNmS3Hc3HRXlk78
        bwFvlF+2ki/cMSkdr5X4VJ5ywENNoyQwIjAPBgNVHRMBAf8EBTADAQH/MA8GA1Ud
        EwEB/wQFMAMBAQAwCgYIKoZIzj0EAwIDRwAwRAIgQAjPhXVHSiBZr1lOOJZ/+H7U
        zvkWkeArx6Ci9mpwfKkCIFLREl7KCmVy1pjr54LgNrQwmh8FnuvLPA1hkR1N5T39
        -----END CERTIFICATE-----
        """

    static let version1WithExtensions = """
        -----BEGIN CERTIFICATE-----
        MIICJjCCAc0CCQDcKVwverLxKDAKBggqhkjOPQQDAjAWMRQwEgYDVQQDDAt0ZXN0
        IGh1YiBDQTAgFw0yNjEyMjkxMTQ1NTdaGA8yMTI2MTIwNTExNDU1N1owFjEUMBIG
        A1UEAwwLdGVzdCBodWIgQ0EwggFLMIIBAwYHKoZIzj0CATCB9wIBATAsBgcqhkjO
        PQEBAiEA/////wAAAAEAAAAAAAAAAAAAAAD///////////////8wWwQg/////wAA
        AAEAAAAAAAAAAAAAAAD///////////////wEIFrGNdiqOpPns+u9VXaYhrxlHQaw
        zFOw9jvOPD4n0mBLAxUAxJ02CIbnBJNqZnjhE50mt4GffpAEQQRrF9Hy4SxCR/i8
        5uVjpEDydwN9gS3rM6D0oTlF2JjClk/jQuL+Gn+bjufrSnwPnhYrzjNXazFezsu2
        QGg3v1H1AiEA/////wAAAAD//////////7zm+q2nF56E87nKwvxjJVECAQEDQgAE
        wtXBa7NquilXD9oSaedTdki2KJ0xWBndqKvZ718HjbaDZktx3Nx0V5ZO/G8Bb5Rf
        tpIv3DEpHa+V+FSecsBDTaMTMBEwDwYDVR0TAQH/BAUwAwEB/zAKBggqhkjOPQQD
        AgNHADBEAiBACM+FdUdKIFmvWU44ln/4ftTO+RaR4CvHoKL2anB8qQIgUtESXsoK
        ZXLWmOvnguA2tDCaHwWe68s8DWGRHU3lPf0=
        -----END CERTIFICATE-----
        """
}
