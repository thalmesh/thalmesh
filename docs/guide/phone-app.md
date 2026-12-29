# Connect the phone app

> Draft. The commands on this page are *(planned)* under these names.

The phone app shows your agents' questions and messages and lets you answer them. It talks only to your own
computers, end to end encrypted. One installation belongs to one person; there are no other users.

## Before you start

The phone must reach the computer that runs Thalmesh, in one of these ways:

- **Same network or Tailscale** (simplest): nothing to configure.
- **Your own domain** behind a reverse proxy: set it up first, then enter its HTTPS address in the app.

## Pair

1. On the computer:

   ```sh
   thalmesh companion pair
   ```

   It shows a QR code and waits.
2. In the app, tap **Add computer** and scan the code. The code carries the address and a one-time ticket, no
   secrets.
3. Both screens show the same short code. Compare them and confirm on the computer. If they differ, cancel: someone
   else is in between.

The app is now paired. It lists the computer, its managers and their open questions.

## Add more computers

Repeat `thalmesh companion pair` on each one. A paired phone can also be allowed to add further devices:
`thalmesh companion pairing on` (only from that computer's own terminal); `pairing off` takes it back.

## Remove a phone

```sh
thalmesh companion devices          # list paired phones
thalmesh companion revoke <device>  # remove one
```
