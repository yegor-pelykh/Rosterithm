<!-- @format -->

# Donation page

This is the static GitHub Pages version of [`/DONATE.md`](../../DONATE.md). The page has no build step, no analytics and no external requests. It is just HTML, CSS, a little JavaScript and locally generated QR codes.

## Before publishing

1. Open `index.html` and check every `address` value in the `COINS` array. Keep the `placeholder` fields as sync tokens.
2. From the repository root, run the generator:
   ```powershell
   .\scripts\generate-donate-qr.ps1
   ```
   It regenerates `qr/*.svg` from the wallet addresses in `index.html`, replaces matching placeholders in `DONATE.md` and `README.md`, and fails if any address from `index.html` is missing from `DONATE.md`.
3. Preview by opening `index.html` directly or with any local static server, and scan a few QR codes with your phone.
4. Check that the orange "Template mode" banner is gone.

The script is PowerShell and does not need Node or npm. It uses a small inline C# QR encoder compiled with `Add-Type`, works on Windows PowerShell 5.1 and PowerShell 7, and is separate from the .NET application build. It exits with code 1 while any address still starts with `YOUR_` or is missing from `DONATE.md`, so a clean run means the page and donation guide are ready. The QR files are 512x512 SVGs generated from the raw address strings with a 2-module margin and error correction level `M`.

## Wallet notes

- **TRON:** keep a little TRX in the wallet so you can move USDT later.
- **Base:** keep a little ETH for gas if you accept USDC.
- **Solana:** keep a little SOL for the token account and future transfers.
- **XRP / XLM:** fund the account's minimum reserve before publishing.
- **TON:** keep a little TON to move funds out.
- **Do not use exchange deposit addresses.** They can rotate, require tags or memos, and get frozen. Use self-custody addresses only.

## Publishing

In the repository settings, open **Pages**, choose **Deploy from a branch**, then `main` and `/docs`.

The page will be available at:

`https://yegor-pelykh.github.io/Rosterithm/donate/`

Put that URL in the repository's **Website** field if you want a direct link from the About section. The README links to both this page and `DONATE.md`, while the GitHub funding link points to `DONATE.md` so the Sponsor button keeps working even if Pages is disabled.

## Changing an address later

Update it in `index.html` and `DONATE.md`, then run `.\scripts\generate-donate-qr.ps1` again. The QR code follows the new address; the old QR is overwritten. If the address is also listed in `README.md`, update it there or use the matching placeholder token so the script keeps it in sync. The README normally links to this page and `DONATE.md` instead of repeating wallet addresses.
