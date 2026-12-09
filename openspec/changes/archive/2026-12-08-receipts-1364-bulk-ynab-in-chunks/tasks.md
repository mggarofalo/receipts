## 1. Implementation
- [x] 1.1 Bulk push checks the rate-limit budget per receipt
- [x] 1.2 Bulk memo sync skips already-synced receipts and defers the ones the budget cannot cover
- [x] 1.3 Client sends bulk push and bulk memo sync in chunks of 100, with progress
- [x] 1.4 Tests for handlers, the memo service and the client hooks
