import Foundation

/// Throwaway public certificates (no keys) for the hub CA checks, made with openssl on the named curve P-256
/// (Go's parser refuses explicit curve parameters): a CA (basicConstraints CA:TRUE), a leaf (CA:FALSE) and one
/// without basicConstraints. Crafted certificates are in the shared vectors, testdata/hubca.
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
}
