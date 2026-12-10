# Proposal: encrypting local content at rest (FloatingTools and Adaptive AI Menu)

Status: **proposal only, not implemented.** Nothing here changes existing files. Any migration would be opt-in, reversible and non-destructive.

## What it would protect, and what it would not

| Threat | Protected? |
|---|---|
| A copy of the profile folder leaving the machine: a backup, a cloud-synced folder, a disk image or a support bundle | **Yes.** It cannot be read without the user's Windows credentials on the original machine. |
| Another Windows user on the same computer, or an administrator reading files offline | **Yes**, while the files are not open. |
| Accidental disclosure: a file attached to an e-mail or committed to source control | **Yes.** |
| Malware running as the same Windows user | **No.** It can call the same Windows API to decrypt, read the apps' memory, or drive their UI. |
| An attacker with the user's password, or an unlocked session | **No.** |
| Content in memory, in crash dumps, on the clipboard, or already sent to an AI provider | **No.** |
| A lost laptop without disk encryption, where the user's password is weak | **Partly.** DPAPI's protection is only as strong as the logon secret. BitLocker or Device Encryption remains the primary control. |

## Scope

- **FloatingTools:**
  - `notes.json` and the Notes asset store (images, PDF copies);
  - saved Quick Chat conversations and their images;
  - calendar events;
  - translation history and saved words;
  - the PDF reader state.
- **AI Menu:** conversations, memory, and logs that may contain text.
- **Not in scope:**
  - settings, which hold no content;
  - the shared spending files, which hold no content and must stay readable to both apps and to the owner;
  - API keys, which are already DPAPI-protected.

## Design

- **Key hierarchy:**
  - **Content key:** one random 256-bit key per app and data folder, created with `RandomNumberGenerator`.
  - **Key wrapping:** the content key is wrapped with **DPAPI (CurrentUser)**, using `ProtectedData.Protect` with an app-specific entropy value. It is stored as `content-key.dpapi` in the data folder.
  - **Windows-backed options:**
    - DPAPI-NG (`NCryptProtectSecret`), with a "LOCAL=user" descriptor;
    - a non-exportable CNG key in the Microsoft Platform Crypto Provider (TPM), to bind the key to this device.

    The TPM option makes device replacement harder (see below), so it should be an owner choice, not the default.
- **Encryption:** AES-256-GCM through .NET's `System.Security.Cryptography.AesGcm`:
  - a 96-bit random nonce per write;
  - a 128-bit tag;
  - associated data binding the ciphertext to its file name, format version and key id, so files cannot be swapped between slots.

  No custom cryptography: only the platform's AEAD and DPAPI.
- **File format:** a small header (magic, version, key id, nonce, tag) followed by the ciphertext. Each file is written as one unit, through the existing temporary-file-and-replace writes. Large assets such as PDFs and images use chunked AEAD (STREAM construction: a per-chunk nonce derived from a counter, with a final-chunk flag), so a PDF does not need to be fully in memory to be decrypted.
- **Key rotation:** a new content key re-encrypts files in the background. Each file's header names its key id, so a rotation can be interrupted and resumed.

## Migration and recovery

- **Opt-in:** a Settings switch, "Encrypt my content on this computer", off by default. It explains what it protects and what it does not.
- **Non-destructive migration:**
  1. Write the encrypted copy beside the plaintext file.
  2. Verify it by decrypting it and comparing hashes.
  3. Replace the plaintext file only after that.
  4. Keep the plaintext as `.pre-encryption` until the owner confirms, or for 7 days. The owner can choose to keep it.
  - Interruptions resume. A failure leaves the plaintext file in place.
- **Turning encryption off:** decrypts everything back in the same verified way.
- **Recovery:** DPAPI keys are tied to the Windows user profile. They survive a password change made by the user, but not an administrator's password reset (unless a domain backup key exists), and not a profile rebuilt from scratch.
  - **Owner-held recovery export:** an encrypted export of the content key, protected by a passphrase the owner chooses (PBKDF2-SHA256 with a high iteration count, or Argon2id from an established library, then AES-GCM). Without it, data lost with the profile cannot be recovered.
  - The app never stores the passphrase.
- **Backups:** backed-up encrypted files are useless without the profile's DPAPI master keys, or the recovery export. Windows File History and OneDrive copies stay encrypted. That is the point, and it is also a recovery risk. The Settings text must say so.
- **Device replacement:**
  - *Profile migrated with its DPAPI keys* (for example Windows' own migration, or a domain roaming profile): works.
  - *Otherwise:* import the recovery export on the new device.
  - *TPM-bound key:* never moves; only the recovery export does.

## Performance

AES-GCM with AES-NI runs at gigabytes per second, so a typical `notes.json` (well under 10 MB) costs milliseconds per save. DPAPI unwrapping happens once per app start. The main costs:
- the first migration of a large asset store, which runs in the background with progress shown;
- search and the PDF reader needing decrypted data in memory, which is already the case today.

## Open questions before implementation

- Whether asset file names or sizes reveal anything (for example, a name derived from the content). If so, use random ids, with the mapping kept inside the encrypted index.
- Whether AI Menu's logs should be encrypted or simply hold less.
- How Settings shows the encryption state and the recovery-export reminder in both languages, using the shared design system.
