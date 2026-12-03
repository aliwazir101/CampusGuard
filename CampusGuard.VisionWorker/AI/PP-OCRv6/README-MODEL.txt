CampusGuard U20.1 PP-OCRv6 Small Shadow Model
===============================================

U20.1 installs a generic multilingual PP-OCRv6 Small recognition ONNX model
and its exact matching dictionary as a SAFE SHADOW BASELINE:

  PP-OCRv6_rec_small.onnx
  ppocrv6_dict.txt

The installer downloads both assets from the pinned RapidOCR PP-OCRv6 model
registry and verifies their SHA-256 hashes before they enter the project.

IMPORTANT
---------
- This generic model is NOT yet fine-tuned on Pakistani number plates.
- It never changes the operational plate, watchlist decision, alert, crop,
  event, or database record.
- Existing CRNN + U19 temporal/glyph/canonical pipeline remains authoritative.
- Shadow results are diagnostic evidence for benchmark and fine-tuning work.

Health check:
  dotnet run --project CampusGuard.VisionWorker -- --anpr-shadow-health

Offline labelled benchmark:
  dotnet run --project CampusGuard.VisionWorker -- \
    --anpr-benchmark "C:\plate-benchmark"

The reader supports the standard PaddleOCR CTC dictionary convention:
  blank + dictionary file lines + appended space
and keeps compatibility with plate-specific exports using:
  blank + dictionary file lines
