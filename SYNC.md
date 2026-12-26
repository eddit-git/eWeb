# Synchronization: design only

eWeb has no synchronization. Nothing in the program connects to a server for it, and there is no switch for it. This page describes how it is meant to work, so that storage and backups do not get in its way.

## Rules

- Off until the user turns it on, per profile, and per kind of data.
- The server only ever sees encrypted records, their size and when they changed.
- Private windows, guest and disposable profiles never take part. Cookies and sign-ins of websites never take part.
- Remote debugging, experiments and folders belong to one PC and are not synchronized.
- The user can choose the server. Deleting the account deletes the records.

## Keys

1. The user chooses a sync password. It never leaves the PC and cannot be recovered.
2. Argon2id turns it and a random salt into 64 bytes: one half proves to the server that the user may read the records, the other half wraps the sync key. The server stores only a hash of the first half.
3. The sync key is random, 256 bits. Every record is encrypted with AES-256-GCM under a key derived from it with HKDF for each kind of data. Kind, record number and revision are bound to the content, so a server cannot swap or rename records unnoticed.
4. On each PC the sync key is stored like the key of the vault: protected with DPAPI, and with the master password if there is one.
5. Changing the password wraps the same key again. Removing a lost PC makes a new sync key and encrypts everything again.

## Records

One record per setting, bookmark, visit, note, workspace or vault entry, with a random number instead of the number in the local table. A table `SyncState (Kind, LocalId, RecordId, Revision, IsDeleted)` connects them and keeps deletions until all PCs know about them.

## Changes on two PCs

The server numbers revisions and refuses a write that is based on an old one. The client then merges and tries again: the later change of a setting wins, visits are joined, a moved bookmark and a renamed one are both kept, and two versions of a note or password become two entries rather than losing one.

A server could hold back new records or offer old ones. The client remembers the highest revision it has seen and says so if a server goes back.

## What exists already

Encryption, key derivation and merging of vault entries are in `eWeb.Vault`. `ProfileParts` in `eWeb.Storage` lists which table belongs to which kind of data. Until there is a server, an encrypted backup carries a profile to another PC.