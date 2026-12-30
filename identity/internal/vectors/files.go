package vectors

import (
	"encoding/json"
	"path/filepath"
)

// Files returns every vector file by its path under identity/testdata.
func Files() map[string]any {
	return map[string]any{
		filepath.Join("keys", "keys.json"):         KeysVectors(),
		filepath.Join("roster", "roster.json"):     RosterVectors(),
		filepath.Join("sas", "sas.json"):           SASVectors(),
		filepath.Join("seal", "seal.json"):         SealVectors(),
		filepath.Join("epoch", "deletion.json"):    EpochVectors(),
		filepath.Join("hubca", "hubca.json"):       HubCAVectors(),
		filepath.Join("keyfiles", "expected.json"): KeyFilesVectors(),
	}
}

// Encode writes a vector file as indented JSON with a final newline.
func Encode(v any) ([]byte, error) {
	b, err := json.MarshalIndent(v, "", "  ")
	if err != nil {
		return nil, err
	}
	return append(b, '\n'), nil
}
