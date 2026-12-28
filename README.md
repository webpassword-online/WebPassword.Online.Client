# webpassword.online.client

**webpassword.online.client** is an open-source Windows desktop application for the [webpassword.online](https://webpassword.online) ecosystem. It derives high-entropy passwords and 256-bit cryptographic keys on demand using a **non-linear traversal algorithm**—from either online Storage Vaults or locally generated offline vault files—and manages dual-slot **AES-256-GCM** encrypted databases (`.wpx`).

This repository is published for **full code transparency and security auditing**—you can inspect every line of code and compile the executable yourself.

---

## ⚠️ Important Security & Backup Notice (Zero-Knowledge)

We do **NOT** know, transmit, or store any of your passwords, coordinates, PINs, backup passphrases, or locally generated vault files on any server.

* **No Data Recovery:** If your local vault files or encrypted `.wpx` databases are lost, deleted, or corrupted—or if you forget your `Offset`, `Local PIN`, or `Backup Passphrase`—**we cannot recover your data under any circumstances**.
* **Unique Generations:** Every local vault generation creates completely new, unique matrices. Passwords or keys derived from a newly generated vault **will not match** previous ones, even with identical coordinates.
* **Mandatory Backups:** Immediately after generating local vaults, create **multiple backup copies** of the entire `LocalVaults` folder and your `.wpx` database files across separate secure media (e.g., encrypted USB flash drives).

---

## Key Features

* **Dual Vault Modes (Online & Local Offline):**
  * **Online Mode:** Retrieves deterministic non-linear slices and 32-byte AES keys over HTTPS without storing credentials on the server. Ideal for cross-device access and zero-exposure sharing.
  * **Local Offline Mode:** Generates 26 ASCII vaults (`A`–`Z`) and a binary master key vault (`secret_vault.key`) locally using hardware randomness (`RandomNumberGenerator`), verified via **SHA-256** integrity hashes. Can be stored on a portable **USB drive** for physical isolation.
* **In-Memory Local PIN / Secret Word:**
  * Optional personal secret entered in the top bar (Local mode only). Derived via **PBKDF2-SHA256** to alter the non-linear traversal path inside local files. Kept **strictly in RAM** and never written to disk.
* **Dual-Slot AES-256-GCM Vaults (`.wpx`):**
  * Encrypts a random 256-bit Master Key into two independent slots: a **Vault Key Slot** (`Offset` from `secret_vault.key`) and an **Offline Backup Passphrase Slot** (PBKDF2-SHA256, 200,000 iterations). Supports encrypting with both slots, `Offset` only, or `Backup Passphrase` only.
  * Auto-detects whether an encrypted `.wpx` file was created with a Local or Online key upon opening.
* **Zero-Exposure Sharing (Online Mode):**
  * Share individual passwords by sending only their coordinates (`Vault Icon`, `Count`, and `Offset`) over separate channels—the password itself never travels over the network.
  * Share entire encrypted `.wpx` databases with family or teammates and transmit only the `Offset` separately.
* **Embedded Vector Graphics & Portable Design:**
  * All mnemonic visual anchors (**Storage Vaults**, **Animals**, **Playing Cards**, **Geometric Shapes**) are embedded directly into the executable. Configuration is saved locally in `settings.json` next to the binary.
* **Composite Multi-Vault Passwords (`Copy +`):**
  * Combine multiple independent slices (e.g., an **Online** slice + a **Local** USB slice) directly inside your clipboard using **Copy +** (`A[1000:16] + H[2000:16]`), with a 30-second clipboard auto-clear timer.
  * **⚠️ Caution:** Never build chains longer than **2–3 parts**, and always record the exact sequence of coordinates (or save the parts as consecutive rows in your `.wpx` database)—**a forgotten sequence cannot be recovered**.

---

## Security & Transparency Notes

* **Audited Cryptographic Primitives:** Built exclusively on standard .NET cryptographic APIs (`AesGcm`, `RandomNumberGenerator`, `SHA256`, `Rfc2898DeriveBytes`).
* **Memory Hygiene:** Sensitive key buffers and derived PIN materials are explicitly wiped from memory after use via `CryptographicOperations.ZeroMemory`.
* **Zero Telemetry:** No analytics, no background tracking, and no third-party telemetry SDKs. Network calls occur *only* when you explicitly query the API in Online mode.

---

## How to Build from Source

You can audit the source code and compile the binary yourself to verify its SHA-256 checksum:

### Prerequisites
* Windows 10 / 11
* [.NET 10.0 SDK](https://microsoft.com) or Visual Studio 2022 / 2026

### Build via CLI
```bash
git clone https://github.com
cd webpassword.online.client

# Build release executable
dotnet publish -c Release -r win-x64 --self-contained false
```
The compiled executable will be placed in `bin/Release/net10.0-windows/win-x64/publish/`.

---

## License & Contact

* **License:** [MIT License](LICENSE)
* **Website:** [https://webpassword.online](https://webpassword.online)
* **Security & Support:** `dev@webpassword.online`
