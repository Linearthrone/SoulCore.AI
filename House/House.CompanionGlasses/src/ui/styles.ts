// Even Realities dark surfaces (#232323 / #2E2E2E / #3E3E3E) with the OS green
// (#3CFA44) and signal red (#FF453A) used for state chips, matching the other
// Even Hub apps the owner will have on the phone.
export const PANEL_CSS = `
  :root { color-scheme: dark; }
  html, body {
    margin: 0; min-height: 100%; background: #232323; color: #E5E5E5;
    font: 16px/1.45 -apple-system, BlinkMacSystemFont, 'Helvetica Neue', system-ui, sans-serif;
    touch-action: manipulation; -webkit-text-size-adjust: 100%; overscroll-behavior: none;
  }
  .panel {
    display: flex; flex-direction: column; gap: 16px;
    width: 100%; max-width: 640px; margin: 0 auto; padding: 20px; box-sizing: border-box;
  }
  header { display: flex; align-items: center; justify-content: space-between; gap: 12px; }
  h1 { font-size: 20px; font-weight: 600; margin: 0; letter-spacing: 0.01em; }
  h2 { font-size: 13px; font-weight: 600; margin: 0 0 4px; color: #A7A7A7;
       text-transform: uppercase; letter-spacing: 0.08em; }
  .sub { margin: 2px 0 0; font-size: 12px; color: #7B7B7B; }
  .card {
    display: flex; flex-direction: column; gap: 8px;
    background: #2E2E2E; border: 1px solid #3E3E3E; border-radius: 12px; padding: 16px;
  }
  label { font-size: 12px; color: #A7A7A7; margin-top: 4px; }
  input {
    width: 100%; box-sizing: border-box; background: #232323; color: #E5E5E5;
    border: 1px solid #3E3E3E; border-radius: 8px; padding: 10px 12px; font-size: 15px;
  }
  input:focus { outline: none; border-color: #3CFA44; }
  .hint { margin: 0; font-size: 11px; color: #7B7B7B; }
  .hint code, footer code { background: #232323; border-radius: 4px; padding: 1px 4px; font-size: 11px; }
  .row { display: flex; gap: 8px; align-items: center; margin-top: 8px; }
  .row input { flex: 1; }
  button {
    background: #3E3E3E; color: #E5E5E5; border: 1px solid #4A4A4A; border-radius: 8px;
    padding: 10px 16px; font-size: 14px; font-weight: 500; cursor: pointer;
  }
  button:active { transform: translateY(1px); }
  button.primary { background: #3CFA44; border-color: #3CFA44; color: #15210F; }
  .chip {
    align-self: flex-start; font-size: 11px; padding: 4px 10px; border-radius: 999px;
    border: 1px solid transparent; letter-spacing: 0.05em; text-transform: uppercase;
  }
  .chip-idle  { color: #A7A7A7; border-color: #3E3E3E; }
  .chip-live  { color: #3CFA44; border-color: #3CFA44; background: rgba(60,250,68,0.08); }
  .chip-busy  { color: #E5C044; border-color: #E5C044; background: rgba(229,192,68,0.08); }
  .chip-error { color: #FF453A; border-color: #FF453A; background: rgba(255,69,58,0.08); }
  .readout {
    background: #232323; border: 1px solid #3E3E3E; border-radius: 8px; padding: 12px;
    font-size: 15px; line-height: 1.5; white-space: pre-wrap; word-break: break-word;
    min-height: 22px;
  }
  .readout.muted { color: #7B7B7B; }
  .log {
    margin: 0; max-height: 180px; overflow: auto; background: #232323; border: 1px solid #3E3E3E;
    border-radius: 8px; padding: 12px; font-size: 11px; line-height: 1.6; color: #A7A7A7;
    font-family: ui-monospace, SFMono-Regular, Menlo, monospace;
    white-space: pre-wrap; word-break: break-word;
  }
  footer { font-size: 11px; color: #7B7B7B; text-align: center; padding-bottom: 12px; }
`
