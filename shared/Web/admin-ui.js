/* Shared administrator presentation. Read-only, same-origin status checks; no authorization changes. */
(() => {
    'use strict';
    if (window.SuiteAdminUI) { window.SuiteAdminUI.mount(); return; }
    const style = document.createElement('style');
    style.textContent = `
    .suiteAdmin { --suite-line: var(--jf-palette-divider, color-mix(in srgb, currentColor 18%, transparent)); --suite-surface: color-mix(in srgb, currentColor 4%, transparent); --suite-accent: var(--jf-palette-primary-main, var(--theme-primary-color, currentColor)); }
    .suiteAdmin .content-primary { max-width: 78rem; margin-inline: auto; padding-bottom: 3rem; }
    .suiteAdmin .content-primary > .sectionTitle { margin-block: .8rem .65rem; font-size: 1.65em; line-height: 1.2; }
    .suiteAdmin h2 { margin-block: 1rem .55rem; font-size: 1.2em; }
    .suiteAdmin h3 { font-size: 1.08em; }
    .suiteAdmin fieldset { min-width: 0; }
    .suiteAdmin [hidden] { display:none!important; }
    .suiteAdmin legend { max-width: 100%; overflow-wrap: anywhere; }
    .suiteAdmin form, .suiteAdmin [data-notification-settings] > div > fieldset, .suiteAdmin .suiteCard { border: 1px solid var(--suite-line); border-radius: .75rem; padding: clamp(.7rem, 1.6vw, 1.1rem); margin-block: .65rem; background: var(--suite-surface); min-width: 0; }
    .suiteAdmin details.suiteCard { padding-block: .35rem; }
    .suiteAdmin details.suiteCard > summary { min-block-size: 2rem; align-content: center; }
    .suiteAdmin p:is([role=status],[role=alert]):empty { margin: 0; min-block-size: 0; }
    .suiteAdmin form form { border: 0; padding: 0; background: none; }
    .suiteAdmin .inputContainer, .suiteAdmin .selectContainer { position: relative; margin-block: .65rem .85rem; }
    .suiteAdmin .inputLabel, .suiteAdmin .selectLabel { display: inline-block; width: auto; }
    .suiteAdmin input:not([type=checkbox]):not([type=radio]), .suiteAdmin select, .suiteAdmin textarea { box-sizing: border-box; max-width: 100%; border-radius: .45rem; }
    .suiteAdmin input:focus-visible, .suiteAdmin select:focus-visible, .suiteAdmin textarea:focus-visible, .suiteAdmin button:focus-visible, .suiteAdmin summary:focus-visible { outline: 2px solid var(--theme-primary-color, currentColor); outline-offset: 3px; }
    .suiteAdmin .checkboxContainer { display: block; height: auto; min-height: 1.8em; margin-block: .45rem; }
    .suiteAdmin .emby-checkbox-label { height: auto; min-height: 1.8em; white-space: normal; }
    .suiteAdmin .checkboxContainer .fieldDescription { margin-block: .5rem; }
    .suiteAdmin .checkboxContainer:has(> .suiteHelp) { display: flex; flex-wrap: wrap; align-items: center; gap: 0 .35rem; }
    .suiteAdmin .checkboxContainer:has(> .suiteHelp) > label { flex: 1 1 10em; min-inline-size: 0; }
    .suiteAdmin .checkboxContainer:has(> .suiteHelp) > .fieldDescription { flex: 1 1 100%; }
    :is(.suiteAdmin, .accountHubDialog) label:has(> input[type=checkbox][role=switch]) {
        display: inline-flex; align-items: center; gap: .65em; min-block-size: 2.5em; cursor: pointer;
    }
    :is(.suiteAdmin, .accountHubDialog) input[type=checkbox][role=switch] {
        appearance: none; position: relative; display: inline-block; flex: none; margin: 0; padding: 0; box-sizing: border-box; font-size: .95rem;
        inline-size: 2.55em; block-size: 1.4em; border: 1px solid currentColor;
        border-radius: 2em; background: transparent; color: inherit; cursor: inherit;
    }
    :is(.suiteAdmin, .accountHubDialog) input[type=checkbox][role=switch]::before {
        content: ''; position: absolute; margin: 0; inset-block-start: 50%; inset-inline-start: .2em;
        inline-size: .85em; block-size: .85em; translate: 0 -50%; border-radius: 50%; background: currentColor;
    }
    :is(.suiteAdmin, .accountHubDialog) input[type=checkbox][role=switch]:checked {
        background: color-mix(in srgb, var(--suite-accent, currentColor) 40%, transparent);
        border-color: color-mix(in srgb, var(--suite-accent, currentColor) 75%, currentColor);
    }
    :is(.suiteAdmin, .accountHubDialog) input[type=checkbox][role=switch]:checked::before { inset-inline-start: calc(100% - 1.05em); }
    :is(.suiteAdmin, .accountHubDialog) input[type=checkbox][role=switch]:focus-visible { outline: 2px solid var(--suite-accent, currentColor); outline-offset: 3px; }
    :is(.suiteAdmin, .accountHubDialog) label:has(> input[type=checkbox][role=switch]:disabled) { opacity: .65; cursor: default; }
    @media (forced-colors: active) {
        :is(.suiteAdmin, .accountHubDialog) input[type=checkbox][role=switch] { appearance: auto; inline-size: 1.25em; }
        :is(.suiteAdmin, .accountHubDialog) input[type=checkbox][role=switch]::before { content: none; }
    }
    .suiteAdmin .hubGrid { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(100%, 18rem), 1fr)); gap: .15rem 1rem; }
    .suiteAdmin .suiteSwitchTable { margin-block:.6rem; border-collapse:separate; border-spacing:0; border:1px solid var(--suite-line); border-radius:.75rem; overflow:hidden; }
    .suiteAdmin .suiteSwitchTable :is(th,td) { vertical-align:middle; padding:.2rem .85rem; overflow-wrap:anywhere; }
    .suiteAdmin .suiteSwitchTable th[scope=col] { background:var(--suite-surface); padding-block:.65rem; }
    .suiteAdmin .suiteSwitchTable th[scope=row] { font-size:1em; font-weight:500; }
    .suiteAdmin .suiteSwitchTable tr > :last-child { width:5rem; text-align:center; }
    .suiteAdmin .suiteSwitchTable tbody:last-child tr:last-child > * { border-bottom:0; }
    .suiteAdmin .suiteSwitchTable tbody tr:has(input:checked) { background:color-mix(in srgb,var(--suite-accent) 6%,transparent); }
    .suiteAdmin .suiteSwitchTable label { display:flex; align-items:center; cursor:pointer; min-block-size:2.75rem; margin:0; }
    .suiteAdmin .suiteSwitchTable td label { justify-content:center; }
    .suiteAdmin button.raised { border-radius: .45rem; margin: .25rem; min-width: 0; padding: .55em .9em; font-size: .9em; }
    .suiteAdmin [role=status]:empty, .suiteAdmin [role=alert]:empty { display: none; }
    .suiteAdmin [role=status], .suiteAdmin [role=alert] { overflow-wrap: anywhere; }
    .suiteAdmin :is([role=status], [role=alert])[data-tone]:not(:empty) {
        border-inline-start: .22em solid var(--suite-state); padding-inline-start: .65em;
    }
    .suiteAdmin .suiteSectionTabs { display: flex; flex-wrap: wrap; gap: .125rem .35rem; min-inline-size: 0; margin-block: 0 .65rem; border-block-end: 1px solid var(--suite-line); }
    .suiteAdmin .suiteSectionTabs > button { flex: 0 1 auto; inline-size: auto; min-inline-size: 0; min-block-size: 2.75rem; margin: 0; padding: .5em .75em; border-radius: .45rem .45rem 0 0; font: inherit; text-transform: none; white-space: normal; }
    .suiteAdmin .suiteSectionTabs > [aria-selected=true] { box-shadow: inset 0 -2px var(--suite-accent); background: var(--suite-surface); }
    .suiteAdmin .suiteSectionTabs > :focus-visible { outline-offset: -3px; }
    .suiteAdmin .suiteSectionTabs > button { overflow-wrap: anywhere; }
    .suiteAdmin .suiteSectionTabs > [aria-selected=true] { font-weight: 600; }
    .suiteAdmin :is(.hubGrid > *, .inputContainer, .selectContainer) { min-inline-size: 0; }
    .suiteAdmin :is(.inputLabel, .selectLabel, .fieldDescription, .suiteStatusBadge, button.raised) {
        max-inline-size: 100%; box-sizing: border-box; overflow-wrap: anywhere; white-space: normal;
    }
    .suiteAdmin :is(button.raised, .suiteSectionTabs > button):disabled { cursor: default; opacity: .6; }
    @media (hover: hover) {
        .suiteAdmin .suiteSectionTabs > button:enabled:hover,
        .suiteAdmin details.suiteCard > summary:hover { background: color-mix(in srgb, var(--suite-accent) 10%, transparent); }
    }
    @media (prefers-reduced-motion: no-preference) {
        :is(.suiteAdmin, .accountHubDialog) input[type=checkbox][role=switch]::before { transition: inset-inline-start .14s ease-out; }
        .suiteAdmin .suiteSectionTabs > button { transition: background-color .14s ease-out; }
    }
    .suiteAdmin table { width: 100%; border-collapse: collapse; }
    .suiteAdmin th { text-align: start; font-size: .9em; }
    .suiteAdmin td, .suiteAdmin th { padding: .8rem; border-bottom: 1px solid var(--suite-line); vertical-align: top; }
    .suiteAdmin tbody tr:hover { background: var(--suite-surface); }
    .suiteAdmin tbody tr:has(input[type=checkbox]:checked) { background:color-mix(in srgb,var(--theme-primary-color,currentColor) 10%,transparent); }
    .suiteTableWrap { overflow:auto; max-width:100%; }
    .suiteAdmin .suiteStatusBadge { display:inline-flex;align-items:baseline;gap:.35rem;border:1px solid color-mix(in srgb,var(--suite-state,currentColor) 38%,transparent);border-radius:2rem;padding:.2rem .6rem;font-size:.85em;background:color-mix(in srgb,var(--suite-state,currentColor) 12%,transparent);color:inherit; }
    .suiteAdmin [data-tone=success],.accountHubDialog [data-tone=success] { --suite-state:var(--jf-palette-success-main,var(--suite-success-color,#26865b)); }
    .suiteAdmin [data-tone=warning],.accountHubDialog [data-tone=warning] { --suite-state:var(--jf-palette-warning-main,var(--suite-warning-color,#b77b17)); }
    .suiteAdmin [data-tone=danger],.accountHubDialog [data-tone=danger] { --suite-state:var(--jf-palette-error-main,var(--suite-danger-color,#d64c62)); }
    .suiteAdmin button[data-tone],.accountHubDialog button[data-tone] { border-inline-start:3px solid var(--suite-state); }
    .suiteAdmin :is([data-suite-settings],[data-suite-local-diagnostics])[hidden] { display:none; }
    .suiteAdmin .suiteStatusGlyph { font-weight:700;flex:none; }
    .suiteAdmin .suiteStatusGlyph::before { content:attr(data-symbol); }
    .suiteAdmin input[type=checkbox],.suiteAdmin input[type=radio] { accent-color:var(--theme-primary-color,var(--jf-palette-primary-main,auto)); }
    .suiteChoiceGroup { display:flex;gap:.4rem;flex-wrap:wrap;border:0;padding:.5rem 0; }
    .suiteChoiceGroup label { display:inline-flex;align-items:center;gap:.35rem;padding:.5rem .75rem;border:1px solid color-mix(in srgb,currentColor 18%,transparent);border-radius:2rem;cursor:pointer; }
    .suiteChoiceGroup label:has(input:checked) { border-color:var(--theme-primary-color,currentColor);background:color-mix(in srgb,var(--theme-primary-color,currentColor) 12%,transparent); }
    .suiteChoiceGroup input { accent-color:var(--theme-primary-color,auto); }
    .accountHubDialog { box-sizing:border-box;position:fixed;inset:0;margin:auto;width:min(64rem,calc(100vw - 2rem));max-width:calc(100vw - 2rem);max-height:calc(100dvh - 2rem);overflow:auto;padding:1.5rem;border:1px solid color-mix(in srgb,currentColor 20%,transparent);border-radius:1rem;background:var(--jf-palette-background-paper,var(--theme-background-color,Canvas));color:var(--jf-palette-text-primary,var(--theme-text-color,CanvasText)); }
    .accountHubDialog h2[data-drag-handle] { cursor:move;touch-action:none; }
    .accountHubDialog::backdrop { background:#0008; }
    .suiteAdmin details.suiteCard > summary { cursor: pointer; font-weight: 600; padding-block: .3rem; }
    .suiteAdmin .suiteExplanation { margin-block: .65rem 1rem; font-size: .9em; line-height: 1.5; }
    .suiteAdmin .suiteExplanation > summary { cursor: pointer; font-weight: 600; width: fit-content; }
    .suiteAdmin .suiteExplanation > :not(summary) { margin-block: .65rem; }
    .suiteAdmin .suiteExplanation li + li { margin-block-start: .4rem; }
    .suiteAdmin .suiteDiagnostics > form { display:flex; flex-wrap:wrap; align-items:end; gap:.75rem; border:0; padding:0; background:none; }
    .suiteAdmin .suiteDiagnostics > form > :is(.inputContainer,.selectContainer) { flex:1 1 10rem; margin:0; }
    .suiteAdmin .suiteDiagnostics > form > .inputContainer { flex-basis:21rem; }
    .suiteAdmin .suiteDiagnostics > form > button { margin:0; }
    .suiteAdmin .suiteDiagnostics summary, .suiteAdmin .suiteDiagnostics dd { overflow-wrap: anywhere; }
    .suiteAdmin .suiteDiagnostics dl { display: grid; grid-template-columns: minmax(0, 10rem) minmax(0, 1fr); gap: .5rem 1rem; }
    .suiteAdmin .suiteDiagnostics dd { margin: 0; white-space: pre-wrap; }
    @media (max-width: 600px) { .suiteAdmin .suiteDiagnostics dl { grid-template-columns: minmax(0, 1fr); } }
    .suiteAdmin pre, .suiteAdmin textarea[data-json] { border: 1px solid var(--suite-line); border-radius: .65rem; padding: 1rem; background: var(--suite-surface); font: .85rem/1.65 ui-monospace, Consolas, monospace; white-space: pre; overflow: auto; max-height: 28rem; tab-size: 2; }
    .suiteAdmin pre code { font: inherit; color: inherit; }
    .suiteAdmin .inputContainer:has(> textarea[data-json]) > label { display: block; margin-block-end: .45rem; }
    .suiteAdmin textarea[data-json] { display: block; inline-size: 100%; min-inline-size: 0; min-block-size: 9rem; block-size: clamp(12rem, 30dvh, 22rem); resize: vertical; color: var(--jf-palette-text-primary,var(--theme-text-color,CanvasText)); background: var(--jf-palette-background-paper,var(--theme-background-color,Canvas)); }
    .suiteAdmin .suiteReference { min-inline-size: 0; overflow-wrap: anywhere; }
    .suiteAdmin .suiteReference h3, .suiteAdmin .suiteReference h4 { margin: 1rem 0 .45rem; }
    .suiteAdmin .suiteReference li + li { margin-block-start: .4rem; }
    .suiteAdmin .suiteReference td code, .suiteAdmin .suiteReference li code, .suiteAdmin .suiteReference p code { padding: .12em .35em; border-radius: .3em; background: var(--suite-surface); overflow-wrap: anywhere; }
    .suiteAdmin .suiteReference span.suiteJsonKey { font-weight: 600; }
    .suiteAdmin .suiteGuideBody { max-block-size: 55dvh; overflow: auto; overscroll-behavior: contain; padding-inline: .5rem; }
    .suiteAdmin .suiteHelp { display: inline-block; vertical-align: middle; margin-inline-start: .45rem; position: relative; font-size: 1rem; font-weight: normal; letter-spacing: normal; }
    .suiteAdmin .suiteHelpButton { display: inline-grid; place-items: center; padding: 0; margin: 0; min-width: 1.75rem; min-height: 1.75rem; background: transparent; color: inherit; font: inherit; cursor: help; }
    .suiteAdmin .suiteHelpButton::before { content: '?'; display: grid; place-items: center; width: 1.25em; height: 1.25em; border: 1px solid var(--suite-line); border-radius: 50%; }
    .suiteAdmin .suiteHelpText { position: absolute; z-index: 100; inset-inline-start: 0; inset-block-start: 100%; width: min(20rem, calc(100vw - 2rem)); box-sizing: border-box; padding: .85rem 1rem; border: 1px solid var(--suite-line); border-radius: .65rem; background: var(--jf-palette-background-paper,var(--theme-background-color,Canvas)); color: var(--jf-palette-text-primary,var(--theme-text-color,CanvasText)); box-shadow: 0 .4rem 1.5rem #0004; font-size: .9rem; line-height: 1.5; white-space: normal; overflow-wrap: anywhere; }
    .suiteAdmin .suiteCodeTools { display: flex; align-items: center; gap: .6rem; flex-wrap: wrap; font-size: .9em; }
    .suiteAdmin .suiteIntegrationBadges, .suiteAdmin .suiteJobBadges { display:grid; grid-template-columns:repeat(auto-fit,minmax(min(100%,10rem),1fr)); gap:.55rem; margin-block:1rem; }
    .suiteAdmin .suiteIntegrationBadge, .suiteAdmin .suiteJobBadge { box-sizing:border-box; width:100%; }
    .suiteAdmin .suiteIntegrationBadge, .suiteAdmin .suiteJobBadge { display:flex; align-items:center; gap:.65rem; border:1px solid var(--suite-line); border-radius:.8rem; background:var(--suite-surface); color:inherit; padding:.65rem .85rem; text-align:start; text-decoration:none; font:inherit; min-width:0; max-width:100%; cursor:pointer; }
    .suiteAdmin .suiteIntegrationBadge > .suiteStatusGlyph { display:inline-grid;place-items:center;inline-size:1.5em;block-size:1.5em;border:1px solid color-mix(in srgb,var(--suite-state,currentColor) 55%,transparent);border-radius:50%;background:color-mix(in srgb,var(--suite-state,currentColor) 15%,transparent); }
    .suiteAdmin .suiteBadgeTitle { display:block; font-size:.85rem; font-weight:600; overflow-wrap:anywhere; }
    .suiteAdmin .suiteBadgeMeta { display:block; font-size:.73rem; opacity:.7; margin-top:.2rem; overflow-wrap:anywhere; }
    .suiteAdmin .suiteBadgeDetail { border-inline-start:3px solid var(--theme-primary-color,currentColor); padding:.7rem 1rem; font-size:.9rem; line-height:1.6; background:var(--suite-surface); overflow-wrap:anywhere; }
    .suiteAdmin .suiteJsonTree { border:1px solid var(--suite-line); border-radius:.7rem; padding:.8rem 1rem; font:.85rem/1.7 ui-monospace,Consolas,monospace; overflow:auto; max-height:32rem; }
    .suiteAdmin .suiteJsonTree details { padding-inline-start:1rem; border-inline-start:1px solid var(--suite-line); margin-block:.2rem; }
    .suiteAdmin .suiteJsonTree summary { cursor:pointer; overflow-wrap:anywhere; }
    .suiteAdmin .suiteJsonLeaf { padding-inline-start:1rem; overflow-wrap:anywhere; white-space:pre-wrap; }
    .suiteAdmin .suiteJsonKey { color:color-mix(in srgb,var(--jf-palette-primary-main,var(--theme-primary-color,#40a9db)) 42%,currentColor); }
    .suiteAdmin .suiteJsonString { color:color-mix(in srgb,var(--jf-palette-success-main,#36b67e) 34%,currentColor); }
    .suiteAdmin .suiteJsonNumber { color:color-mix(in srgb,var(--jf-palette-warning-main,#d2a052) 34%,currentColor); }
    .suiteAdmin .suiteJsonLiteral { color:color-mix(in srgb,var(--jf-palette-secondary-main,#aa80d6) 34%,currentColor); }
    .suiteAdmin .suiteJsonTree button, .suiteAdmin .suiteCodeTools button { color:inherit; background:var(--suite-surface); border:1px solid var(--suite-line); border-radius:.4rem; padding:.35rem .6rem; cursor:pointer; }
    @media (max-width: 600px) {
        .suiteAdmin .content-primary { padding-inline: 1rem; }
        .suiteAdmin :is(form, .suiteCard) { padding: .85rem; }
        .suiteAdmin .hubGrid { grid-template-columns: minmax(0, 1fr); }
        .suiteAdmin .suiteSectionTabs { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(100%, 8rem), 1fr)); gap: .35rem; padding-block-end: .35rem; }
        .suiteAdmin .suiteSectionTabs > button { padding-inline: .55em; border-radius: .45rem; }
        .suiteAdmin :is(td, th) { padding: .55rem; }
        .suiteAdmin button.raised { min-block-size: 2.75rem; max-inline-size: calc(100% - .5rem); }
        .accountHubDialog { padding: 1rem; }
        .suiteAdmin .suiteHelpButton { min-height: 2rem; min-width: 2rem; }
        .suiteAdmin details.suiteCard > summary { min-block-size: 2.25rem; align-content: center; }
    }
    .suiteAdmin .suiteChoices { display:grid; position:relative; isolation:isolate; grid-auto-flow:column; grid-auto-columns:1fr; max-inline-size:100%; inline-size:fit-content; border-radius:.75rem; border:1px solid var(--suite-line); background:var(--suite-surface); }
    .suiteAdmin .suiteChoices::before { content:""; position:absolute; inset-block:2px; inset-inline-start:2px; width:calc(100% / var(--count) - 4px); border-radius:.6rem; background:color-mix(in srgb,var(--suite-accent) 19%,transparent); box-shadow:inset 0 0 0 1px var(--suite-accent); z-index:-1; }
    .suiteAdmin .suiteChoices > span { display:grid; place-items:center; text-align:center; min-block-size:2.65rem; padding-inline:.8em; font-size:.9em; line-height:1.2; overflow-wrap:anywhere; cursor:pointer; }
    .suiteAdmin .suiteChoices > span:hover { text-decoration:underline; text-underline-offset:.2em; }
    .suiteAdmin select.suiteChoiceInput { position:absolute; clip-path:inset(50%); width:1px; height:1px; padding:0; margin:0; border:0; }
    .suiteAdmin select.suiteChoiceInput ~ .selectArrowContainer { display:none; }
    .suiteAdmin .suiteChoiceInput:focus-visible + .suiteChoices { outline:2px solid currentColor; outline-offset:2px; }
    .suiteAdmin .suiteChoiceInput:disabled + .suiteChoices { opacity:.55; pointer-events:none; }
    .suiteAdmin .suiteChoiceInput:not(:has(option:checked)) + .suiteChoices::before { display:none; }
    ${[1,2,3,4,5].map(i=>`
    .suiteAdmin .suiteChoiceInput:has(option:nth-child(${i}):checked) + .suiteChoices::before { inset-inline-start:calc(${i-1} * 100% / var(--count) + 2px); }
    .suiteAdmin .suiteChoiceInput:has(option:nth-child(${i}):checked) + .suiteChoices > :nth-child(${i}) { font-weight:700; }
    .suiteAdmin .suiteChoiceInput:has(option:nth-child(${i}):disabled) + .suiteChoices > :nth-child(${i}) { opacity:.5; cursor:not-allowed; }`).join('')}
    @media (prefers-reduced-motion:no-preference) { .suiteAdmin .suiteChoices::before { transition:inset-inline-start .18s ease-out; } }
    @media (forced-colors:active) { .suiteAdmin .suiteChoices::before { outline:2px solid Highlight; } }
    .suiteAdmin .content-primary :is(h2,h3,legend) { line-height:1.3; font-weight:650; }
    .suiteAdmin .content-primary :is(.inputLabel,.selectLabel) { font-weight:550; font-size:.92em; line-height:1.45; }
    .suiteAdmin :is(.inputContainer,.selectContainer) :is(.emby-input,.emby-select):not(.suiteChoiceInput) { border-radius:.65rem; min-height:2.65rem; border:1px solid var(--suite-line); }
    .suiteAdmin :is(.inputContainer,.selectContainer) :is(.emby-input,.emby-select):focus { border-color:var(--suite-accent); }
    .suiteAdmin :is(button.raised,.suiteSectionTabs > button) { font-weight:550; text-transform:none; }
    .suiteAdmin button.raised { border-radius:.65rem; min-height:2.5rem; box-shadow:none; }
    .suiteAdmin button.raised.button-submit { font-weight:700; border-inline-start:0; }
    .suiteAdmin button.raised[data-tone=danger]:not(:disabled) { background:color-mix(in srgb,var(--suite-state) 15%,transparent); color:inherit; }
    .suiteAdmin .content-primary > .suiteSectionTabs, .suiteAdmin .hubContent > .suiteSectionTabs { gap:.3rem; border:0; }
    .suiteAdmin .suiteSectionTabs > button { border-radius:.65rem; }
    .suiteAdmin .suiteSectionTabs > [aria-selected=true] { background:color-mix(in srgb,var(--suite-accent) 12%,transparent); font-weight:700; }
    .suiteAdmin details.suiteCard > summary { list-style:none; position:relative; padding-inline-end:2rem; line-height:1.4; border-radius:.5rem; }
    .suiteAdmin details.suiteCard > summary::-webkit-details-marker { display:none; }
    .suiteAdmin details.suiteCard > summary::after { content:''; position:absolute; inset-inline-end:.65rem; top:50%; width:.45rem; height:.45rem; border:solid currentColor; border-width:0 2px 2px 0; transform:translateY(-70%) rotate(45deg); }
    .suiteAdmin details.suiteCard[open] > summary::after { transform:translateY(-30%) rotate(225deg); }
    .suiteAdmin details.suiteCard[open] > summary { margin-bottom:.55rem; }
    .suiteAdmin .suiteCard:focus-within { border-color:color-mix(in srgb,var(--suite-accent) 38%,var(--suite-line)); }
    .suiteAdmin .suiteTableWrap { border-radius:.75rem; }
    .suiteAdmin .suiteTableWrap thead { background:var(--suite-surface); }
    .suiteAdmin .suiteTableWrap td { vertical-align:middle; }
    .suiteAdmin .suiteStatusBadge { font-weight:550; line-height:1.3; }
    .suiteAdmin .suiteHelp { min-inline-size:1.65rem; min-block-size:1.65rem; }
    .suiteAdmin :is(summary,button,input,select,textarea) { scroll-margin-block:5rem; }
    .suiteAdmin [role=alert]:not(:empty) { line-height:1.45; }
    @media (max-width:600px) {
        .suiteAdmin .suiteSectionTabs { grid-template-columns:repeat(auto-fit,minmax(min(100%,6.5rem),1fr)); }
        .suiteAdmin .suiteSectionTabs > button { font-size:.9em; padding-inline:.35rem; }
        .suiteAdmin button.raised { min-block-size:2.75rem; }
    }
    @media (prefers-reduced-motion: reduce) { .suiteAdmin * { scroll-behavior: auto; } }
    `;
    document.head.append(style);
    let sequence = 0;
    function help(text, label = 'More information') {
        const wrap = document.createElement('span'), button = document.createElement('button'), tip = document.createElement('span');
        wrap.className = 'suiteHelp'; button.setAttribute('is', 'emby-button'); button.className = 'emby-button button-flat suiteHelpButton'; button.type = 'button'; button.setAttribute('aria-label', label);
        tip.className = 'suiteHelpText'; tip.id = 'suite-help-' + (++sequence); tip.role = 'tooltip'; tip.textContent = text; tip.hidden = true;
        button.setAttribute('aria-controls', tip.id); button.setAttribute('aria-describedby',tip.id); button.setAttribute('aria-expanded', 'false');
        const show = () => {
            tip.hidden = false; button.setAttribute('aria-expanded', 'true'); tip.style.transform = '';
            // A transform can move the painted bubble inside the viewport while
            // its original box still expands document scroll overflow. Position
            // the actual absolute box instead, including in RTL layouts.
            tip.style.insetInlineStart = 'auto'; tip.style.right = 'auto'; tip.style.left = '0px';
            const box = tip.getBoundingClientRect(), left = Math.max(8, Math.min(box.left, window.innerWidth - box.width - 8));
            tip.style.left = (left - box.left) + 'px';
        };
        const hide = () => { tip.hidden = true; button.setAttribute('aria-expanded', 'false'); };
        let pinned=false;
        button.onclick = () => { if(pinned&&!tip.hidden){hide();pinned=false;}else{show();pinned=true;} };
        wrap.onmouseenter = show;
        wrap.onmouseleave = () => { if (!wrap.contains(document.activeElement)) hide(); };
        button.onfocus = show;
        wrap.onfocusout = event => { if (!wrap.contains(event.relatedTarget)) {pinned=false;hide();} };
        wrap.onkeydown = event => { if (event.key === 'Escape' && !tip.hidden) { hide(); event.stopPropagation(); } };
        wrap.append(button, tip); return wrap;
    }
    const normal = value => Array.isArray(value) ? value.map(normal) : value && typeof value === 'object' ? Object.fromEntries(Object.entries(value).map(([key,item]) => [key[0].toLowerCase()+key.slice(1),normal(item)])) : value;
    const catalog = [
        ['account-hub','Account Hub','bc9c3d3e-6da3-4ee5-91cd-c429d58ad901'], ['notifications','Notifications','c18d78ec-4b70-47cf-a0d2-936d987c37ba'],
        ['discord-bridge','Discord Bridge','4b047046-a550-4415-b204-4206f1f18201'], ['private-syncplay','Private SyncPlay','09514a9e-f7a0-4c5a-91bc-3a46338298ca'],
        ['deletion-queue','Deletion Requests','3de88ba1-6d5c-49f5-854b-65a72f473f21']
    ];
    function renderBadges(state) {
        state.host.replaceChildren();
        for (const [id,name,guid] of state.catalog) {
            const candidates = (state.plugins || []).filter(p => guid && p.id?.replaceAll('-','').toLowerCase() === guid.replaceAll('-','').toLowerCase()).sort((a,b)=>String(b.version).localeCompare(String(a.version),undefined,{numeric:true}));
            const plugin = candidates.find(p=>p.status==='Active') || candidates[0];
            const update = state.overrides.get(id), loaded = plugin?.status === 'Active';
            const status = update?.state || (state.plugins ? plugin ? loaded ? 'Loaded' : String(plugin.status || 'Unavailable') : 'Not installed' : 'Not verified');
            const version = update?.version || plugin?.version;
            const button = document.createElement('button'); button.type='button'; button.className='suiteIntegrationBadge'; button.dataset.plugin=id;
            const tone = update?.working === false ? 'warning' : update?.working === true ? 'success' : 'neutral';
            button.dataset.tone = tone;
            const icon = statusGlyph(tone);
            const labels=document.createElement('span'), title=document.createElement('span'), meta=document.createElement('span');title.className='suiteBadgeTitle';meta.className='suiteBadgeMeta';
            title.textContent=name;meta.textContent=status+(version ? ' · v'+version : ''); labels.append(title,meta);button.append(icon,labels);
            button.setAttribute('aria-expanded','false');button.onclick=()=>{
                const opened=state.detail.dataset.plugin===id && !state.detail.hidden;
                for(const b of state.host.querySelectorAll('button')) b.setAttribute('aria-expanded','false');
                state.detail.hidden=opened;state.detail.dataset.plugin=id;button.setAttribute('aria-expanded',String(!opened));
                state.detail.textContent=name+': '+(update?.detail || (!state.plugins?'Could not verify the plugin inventory.':plugin ? loaded ? 'Plugin is loaded. This does not test its connections.' : 'Enable a compatible version in Dashboard → Plugins and restart Jellyfin.' : 'Not installed. Only features requiring this plugin are unavailable.'));
            };state.host.append(button);
        }
    }
    async function jsonGet(path,signal) {
        const response=await fetch(ApiClient.getUrl(path),{cache:'no-store',credentials:'omit',signal,headers:{Authorization:'MediaBrowser Token="'+encodeURIComponent(ApiClient.accessToken())+'"'}});
        if(!response.ok)throw Error('Status unavailable');return normal(await response.json());
    }
    function statusWidgets(root,owner) {
        const panel=root.querySelector('[data-suite-status]');
        const host=root.querySelector('[data-suite-integrations]');
        if(!panel||!host)return;
        host.classList.add('suiteIntegrationBadges');host.setAttribute('aria-label','Plugin integration status');
        const detail=document.createElement('div');detail.className='suiteBadgeDetail';detail.hidden=true;host.insertAdjacentElement('afterend',detail);
        const managerId=root.closest('[data-manager-id]')?.dataset.managerId;
        const state={host,detail,owner,overrides:new Map(),catalog:catalog.filter(([id])=>id===owner)
            .map(([id,name,guid])=>[id,name,managerId||guid])};
        const integration=(id,update)=>state.overrides.set(id,update);
        let controller,epoch=0,visible=true,identityToken;
        const jobs=[['DeletionQueue.RemovalMaintenance','Rules, safety & removal'],['DeletionQueue.OverlayGeneration','Artwork overlays']];
        async function refresh(){
            const token=window.ApiClient?.accessToken?.();
            if(!visible||!panel.open||controller||!token)return;
            identityToken=token;
            controller=new AbortController();const current=++epoch,signal=controller.signal;
            const active=()=>current===epoch&&!signal.aborted&&root.isConnected&&token===window.ApiClient?.accessToken?.();
            try{
            state.overrides.clear();state.plugins=undefined;host.textContent='Checking plugin status…';
            if(typeof ApiClient==='undefined'||typeof fetch!=='function')return;
            try {const plugins=await jsonGet('Plugins',signal);if(!active())return;if(Array.isArray(plugins))state.plugins=plugins;}catch{/* Do not turn a failed inventory read into a missing plugin. */}
            if(!active())return;
            const routes={notifications:'Notifications/api/v1/settings/notifications','discord-bridge':'DiscordBridge/admin/v1/settings','deletion-queue':'DeletionQueue/admin/status?storageOnly=true'};
            await Promise.allSettled(state.catalog.filter(([id,,guid])=>routes[id]&&state.plugins?.some(p=>p.status==='Active'&&p.id?.replaceAll('-','').toLowerCase()===guid.replaceAll('-',''))).map(async ([id])=>{
                try {
                    const result=await jsonGet(routes[id],signal);if(!active())return;
                    const data=result.data||result;
                    if(id==='discord-bridge')integration(id,{working:data.connected===true,state:data.connected?'Bot connected':data.state==='disabled'?'Bot off':'Bot not connected',detail:'This is the gateway status, not a delivery test.'});
                    else if(id==='deletion-queue')integration(id,{working:data.storageAvailable===true,state:data.storageAvailable?'Storage available':'Storage unavailable',detail:'Storage does not establish removal readiness.'});
                    else integration(id,{working:true,state:'Settings available',detail:'Administrator settings respond. Delivery has not been tested.'});
                }catch{if(active())integration(id,{working:false,state:'Not verified',detail:'Current settings or service status could not be read.'});}
            }));
            if(!active())return;
            renderBadges(state);
            if(owner!=='deletion-queue')return;
            try {const tasks=await jsonGet('ScheduledTasks',signal);if(!active())return;
                for(const place of root.querySelectorAll('[data-suite-jobs]')){place.classList.add('suiteJobBadges');place.replaceChildren();
                    for(const [key,name]of jobs){const task=tasks.find(t=>t.key===key),link=document.createElement('a');link.className='suiteJobBadge';link.href='#/dashboard/tasks'+(task?'/'+encodeURIComponent(task.id):'');
                        const labels=document.createElement('span'),title=document.createElement('span'),cycle=document.createElement('span');title.className='suiteBadgeTitle';cycle.className='suiteBadgeMeta';title.textContent=name;
                        cycle.textContent=task?(task.triggers?.map(t=>{const time=new Intl.DateTimeFormat(undefined,{hour:'numeric',minute:'2-digit',timeZone:'UTC'}).format(new Date(Number(t.timeOfDayTicks||0)/10000));return t.type==='DailyTrigger'?'Daily · '+time:t.type==='WeeklyTrigger'?'Weekly · '+t.dayOfWeek+' · '+time:t.type==='IntervalTrigger'?'Every '+Number((Number(t.intervalTicks)/36000000000).toFixed(2))+' hours':'On startup';}).join(' / ')||'Manual only'):'Task not installed';
                        labels.append(title,cycle);link.append(labels);place.append(link);
                    }
                }
            }catch{if(active())for(const place of root.querySelectorAll('[data-suite-jobs]'))place.textContent='Scheduled-task status unavailable. Open Dashboard → Scheduled Tasks.';}
            }finally{if(current===epoch)controller=undefined;}
        }
        const stop=()=>{epoch++;controller?.abort();controller=undefined;detail.hidden=true;detail.replaceChildren();host.replaceChildren();root.querySelector('[data-suite-jobs]')?.replaceChildren();};
        const checkIdentity=()=>{if(visible&&identityToken!==window.ApiClient?.accessToken?.()){stop();void refresh();}};
        const hide=()=>{visible=false;stop();};
        panel.addEventListener('toggle',()=>panel.open?refresh():stop());
        root.addEventListener('suite-diagnostics-show',()=>{visible=true;void refresh();});
        root.addEventListener('suite-diagnostics-hide',hide);
        root.addEventListener('suite-diagnostics-destroy',()=>{hide();window.removeEventListener('focus',checkIdentity);window.removeEventListener('storage',checkIdentity);});
        window.addEventListener('focus',checkIdentity);window.addEventListener('storage',checkIdentity);
        refresh();
    }
    function highlight(code,text,language='json'){
        const tokens=language==='yaml'
            ? /("(?:\\.|[^"\\])*"|'(?:''|[^'])*'|(?<=^[\t ]*)[A-Za-z_][\w.-]*(?=[ \t]*:))|(?<![\w.])(?:true|false|null|-?\d+(?:\.\d+)?(?:[eE][+-]?\d+)?)(?![\w.])/gm
            : /"(?:\\.|[^"\\])*"|\b(?:true|false|null)\b|-?\d+(?:\.\d+)?(?:[eE][+-]?\d+)?/g;
        const fragment=document.createDocumentFragment();let at=0,count=0;
        for(const match of text.matchAll(tokens)){
            if(++count>16000){code.textContent=text;return;}
            fragment.append(document.createTextNode(text.slice(at,match.index)));
            const span=document.createElement('span'),quote=/^["']/.test(match[0]),key=(quote||match[1])&&/^[ \t]*:/.test(text.slice(match.index+match[0].length,match.index+match[0].length+64));
            span.className=key?'suiteJsonKey':quote?'suiteJsonString':/^-?\d/.test(match[0])?'suiteJsonNumber':'suiteJsonLiteral';
            span.textContent=match[0];fragment.append(span);at=match.index+match[0].length;
        }
        fragment.append(document.createTextNode(text.slice(at)));code.replaceChildren(fragment);
    }
    function renderCode(pre,text,language='text'){
        const code=document.createElement('code');code.className='language-'+language;
        if((language==='json'||language==='yaml')&&text.length<=200000)highlight(code,text,language);else code.textContent=text;
        pre.replaceChildren(code);
    }
    function formatJson(text){
        JSON.parse(text); // Validate, but preserve duplicate keys and numeric literals for the importer to review.
        const tokens=text.match(/"(?:\\.|[^"\\])*"|[{}\[\]:,]|[^{}\[\]:,\s]+/g),out=[];
        let depth=0;const newline=()=>'\n'+'  '.repeat(depth);
        for(const [i,token] of tokens.entries()){
            const previous=tokens[i-1],next=tokens[i+1];
            if(token==='{'||token==='['){out.push(token);depth++;if(next!=='}'&&next!==']')out.push(newline());}
            else if(token==='}'||token===']'){depth--;if(previous!=='{'&&previous!=='[')out.push(newline());out.push(token);}
            else if(token===',')out.push(',',newline());
            else if(token===':')out.push(': ');
            else out.push(token);
            if(depth>128||out.length>200000)throw Error('Too large to format');
        }
        const formatted=out.join('');if(formatted.length>262144)throw RangeError();return formatted;
    }
    // A small text-only renderer for the suite's authored guides. No embedded
    // HTML, external resources, or linkification of server-supplied text.
    function guideContent(text){
        const host=document.createElement('div');host.className='suiteReference suiteGuideBody';host.tabIndex=0;
        host.setAttribute('role','region');host.setAttribute('aria-label','Authoring guide');
        const lines=text.split(/\r?\n/);let list=null,paragraph=null;
        const inline=(node,value)=>{
            for(const [i,part] of value.split(/(`[^`\n]+`)/).entries()){
                if(i%2){const code=document.createElement('code');code.textContent=part.slice(1,-1);node.append(code);}else node.append(document.createTextNode(part));
            }
        };
        for(let i=0;i<lines.length;i++){
            const line=lines[i],heading=/^(#{1,3}) (.+)$/.exec(line),fence=/^```(json|yaml|text)?$/.exec(line);
            if(!line.trim()){list=paragraph=null;continue;}
            if(fence){
                const code=[];while(i+1<lines.length&&lines[i+1]!=='```')code.push(lines[++i]);
                if(lines[i+1]==='```')i++;const pre=document.createElement('pre');pre.dataset.suiteJsonSkip='true';pre.tabIndex=0;
                pre.setAttribute('aria-label',(fence[1]||'Text').toUpperCase()+' example');renderCode(pre,code.join('\n'),fence[1]||'text');host.append(pre);list=paragraph=null;
            }else if(heading){
                const title=document.createElement(heading[1].length===1?'h3':'h4');inline(title,heading[2]);host.append(title);list=paragraph=null;
            }else if(line.startsWith('- ')){
                if(!list){list=document.createElement('ul');host.append(list);}const item=document.createElement('li');inline(item,line.slice(2));list.append(item);paragraph=null;
            }else{
                if(!paragraph){paragraph=document.createElement('p');host.append(paragraph);}else paragraph.append(' ');inline(paragraph,line);list=null;
            }
        }
        return host;
    }
    function jsonTree(host,value){
        host.replaceChildren();
        function entry(parent,key,item,depth){
            if(item===null||typeof item!=='object'){const line=document.createElement('div');line.className='suiteJsonLeaf';const k=document.createElement('span');k.className='suiteJsonKey';k.textContent=key+': ';const v=document.createElement('span');v.className=typeof item==='string'?'suiteJsonString':typeof item==='number'?'suiteJsonNumber':'suiteJsonLiteral';v.textContent=JSON.stringify(item);line.append(k,v);parent.append(line);return;}
            const details=document.createElement('details'),summary=document.createElement('summary');const entries=Object.entries(item);const kind=item.Kind||item.kind,at=item.At||item.at;
            summary.textContent=key+(kind?' · '+kind+(at?' · '+String(at).slice(0,19).replace('T',' '):''):'')+' · '+entries.length+(Array.isArray(item)?' items':' fields');details.append(summary);parent.append(details);let rendered=false;
            details.addEventListener('toggle',()=>{if(!details.isConnected||!details.open||rendered)return;rendered=true;if(depth>=12){const raw=document.createElement('pre');raw.dataset.suiteJsonSkip='true';raw.textContent=JSON.stringify(item,null,2);details.append(raw);return;}
                let offset=0;const more=document.createElement('button');more.type='button';more.textContent='Show next 100';const next=()=>{more.remove();for(const [child,val]of entries.slice(offset,offset+100))entry(details,child,val,depth+1);offset+=100;if(offset<entries.length)details.append(more);};more.onclick=next;next();});
            if(depth===0)details.open=true;
        }
        entry(host,Array.isArray(value)?'Entries':'Object',value,0);
    }
    let diagnosticControlSequence=0;
    function diagnostics(root,owner){
        const host=root.querySelector('[data-suite-errors]');
        if(!host)return;
        const create=(tag,text)=>{const node=document.createElement(tag);if(text!==undefined)node.textContent=text;return node;};
        const field=(caption,control)=>{
            const select=control.tagName==='SELECT',wrapper=create('div'),label=create('label',caption);wrapper.className=select?'selectContainer':'inputContainer';
            control.id='suiteDiagnosticControl-'+(++diagnosticControlSequence);label.htmlFor=control.id;label.className=select?'selectLabel selectLabelUnfocused':'inputLabel inputLabelUnfocused';control.labelElement=label;
            control.addEventListener('focus',()=>{label.classList.add(select?'selectLabelFocused':'inputLabelFocused');label.classList.remove(select?'selectLabelUnfocused':'inputLabelUnfocused');});
            control.addEventListener('blur',()=>{label.classList.remove(select?'selectLabelFocused':'inputLabelFocused');label.classList.add(select?'selectLabelUnfocused':'inputLabelUnfocused');});
            wrapper.append(label,control);
            if(select){control.classList.add('emby-select-withcolor');const arrow=create('div'),icon=create('span');arrow.className='selectArrowContainer';arrow.setAttribute('aria-hidden','true');icon.className='selectArrow material-icons keyboard_arrow_down';arrow.append(icon);wrapper.append(arrow);}
            return wrapper;
        };
        const panel=create('details');panel.className='suiteCard suiteDiagnostics';panel.append(create('summary','Error history'));
        const form=create('form');const input=create('input');input.className='emby-input';input.setAttribute('is','emby-input');input.setAttribute('aria-label','Error ID');input.maxLength=36;input.autocomplete='off';
        const level=create('select');level.className='emby-select';level.setAttribute('is','emby-select');level.setAttribute('aria-label','Level');const allLevels=create('option','All levels');allLevels.value='';level.append(allLevels);
        for(const value of ['debug','info','warning','error','critical']){const option=create('option',value);option.value=value;level.append(option);}
        const button=(text,action)=>{const node=create('button',text);node.type='button';node.className='emby-button raised';node.setAttribute('is','emby-button');node.onclick=action;return node;};
        const status=create('p'),list=create('div'),requests=new Set();status.setAttribute('role','status');let revision,skip=0,generation=0,active=true,busy=false,pendingLoad=false,identityToken=window.ApiClient?.accessToken?.();
        const minimum=create('select');minimum.className='emby-select';minimum.setAttribute('is','emby-select');minimum.setAttribute('aria-label','Minimum recorded diagnostic level');for(const value of ['debug','info','warning','error','critical']){const option=create('option',value);option.value=value;minimum.append(option);}
        const settings=create('details');settings.append(create('summary','Recording settings'),create('p','The level applies to all suite plugins. Each source keeps up to 1,600 records for up to 90 days, with separate limits by severity. Clearing records does not retry actions.'),field('Minimum recorded diagnostic level',minimum));
        const confirmation=create('input');confirmation.className='emby-input';confirmation.setAttribute('is','emby-input');confirmation.setAttribute('aria-label','Type CLEAR DIAGNOSTICS to clear selected errors');confirmation.autocomplete='off';
        const current=()=>active&&root.isConnected;
        async function request(path,body){
            identityChanged();const token=window.ApiClient?.accessToken?.();if(!token)throw Error();const epoch=generation,controller=new AbortController();requests.add(controller);const deadline=setTimeout(()=>controller.abort(),15000);
            try{
                const response=await fetch(window.ApiClient.getUrl('SuiteDiagnostics/api/v1/'+path),{method:body?'POST':'GET',headers:{Authorization:'MediaBrowser Token="'+token+'"',...(body?{'Content-Type':'application/json'}:{})},body:body?JSON.stringify(body):undefined,credentials:'omit',cache:'no-store',signal:controller.signal});
                const value=await response.json();if(!current()||epoch!==generation)throw Error();if(token!==window.ApiClient?.accessToken?.()){identityChanged();throw Error();}if(!response.ok||!value.ok){list.replaceChildren();revision=undefined;const error=Error();error.diagnosticKind=value.error?.code==='diagnostics_busy'?'busy':value.error?.code==='diagnostics_unavailable'?'storage':'other';throw error;}return value.data;
            }finally{clearTimeout(deadline);requests.delete(controller);}
        }
        async function load(){
            identityChanged();if(!current())return;if(busy){pendingLoad=true;return;}
            list.replaceChildren();resetSelection();revision=undefined;
            if(input.value&&!/^[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}$/i.test(input.value)){status.textContent='Enter a valid error ID.';return;}
            busy=true;const epoch=generation,query={id:input.value,source:owner,level:input.value?'':level.value,skip:String(input.value?0:skip)};status.textContent='Loading diagnostics…';
            try{
                const data=await request('errors?'+new URLSearchParams(query));
                if(!current()||epoch!==generation||pendingLoad)return;
                revision=data.settings.revision;minimum.value=data.settings.minimumLevel;
                newer.hidden=newer.disabled=query.skip==='0';
                if (!data.items.length) {
                    status.textContent='No matching retained records.';
                    return;
                }
                const body=create('tbody'),table=create('table'),head=create('thead'),header=create('tr'),selectAll=create('input');selectAll.type='checkbox';selectAll.setAttribute('aria-label','Select all shown errors');
                for(const label of ['','Time','Level','Error','Details']){const cell=create('th',label);cell.scope='col';header.append(cell);}header.firstChild.append(selectAll);head.append(header);table.append(head,body);list.className='suiteTableWrap';
                selectAll.onchange=()=>{for(const input of body.querySelectorAll('[data-diagnostic-id]'))input.checked=selectAll.checked;};
                table.onchange = () => {
                    confirmation.value = '';
                    removeSelected.hidden = !body.querySelector('[data-diagnostic-id]:checked');
                };
                for(const row of data.items){
                    const entry=create('details'),summary=create('summary'),check=create('input');check.type='checkbox';check.dataset.diagnosticId=row.id;check.setAttribute('aria-label','Select error '+row.id);
                    summary.textContent='Inspect';entry.append(summary);
                    check.onchange=()=>{const inputs=[...body.querySelectorAll('[data-diagnostic-id]')];selectAll.checked=inputs.every(i=>i.checked);selectAll.indeterminate=inputs.some(i=>i.checked)&&!selectAll.checked;};
                    const inspect=()=>{
                        if(!entry.open)return;
                        entry.removeEventListener('toggle',inspect);
                        const details=create('dl');
                        for(const [label,value]of [['Error ID',row.id],['Plugin',row.source],['Plugin version',row.pluginVersion],['Status',row.statusCode],['Operation',row.operation],['Exception type',row.exceptionType]])
                            if(value!=null&&value!=='')details.append(create('dt',label),create('dd',String(value)));
                        entry.append(details);
                        if(row.frames){const frames=create('pre');frames.dataset.suiteJsonSkip='true';frames.tabIndex=0;frames.setAttribute('aria-label','Stack trace');renderCode(frames,row.frames);entry.append(frames);}
                    };
                    if(query.id){entry.open=true;inspect();}else entry.addEventListener('toggle',inspect);
                     const tr=create('tr');for(const value of [check,new Date(row.createdAt).toLocaleString(),badge(row.level,['error','critical'].includes(row.level)?'danger':row.level==='warning'?'warning':'neutral'),row.code,entry]){const cell=create('td');cell.append(value instanceof Node?value:document.createTextNode(String(value??'—')));tr.append(cell);}body.append(tr);
                }
                list.append(table);
                status.textContent=query.id?'1 record shown.':`Records ${Number(query.skip)+1}–${Number(query.skip)+data.items.length}`;
                older.hidden=older.disabled=data.items.length<100;
            }catch(error){if(current()&&epoch===generation&&!pendingLoad)status.textContent=error?.diagnosticKind==='busy'?'Diagnostics are busy. Use Search errors again after the current operation finishes. No plugin actions were retried.':error?.diagnosticKind==='storage'?'Diagnostics storage needs recovery. Check access to the original store. If it is missing or incompatible, stop Jellyfin and restore its original diagnostics database and marker; do not reset history. No plugin actions were retried.':'Diagnostics are unavailable or administrator authorization is required. No plugin actions were retried.';}
            finally{if(epoch===generation){busy=false;if(pendingLoad){pendingLoad=false;void load();}}}
        }
        form.onsubmit=event=>{event.preventDefault();event.stopPropagation();skip=0;void load();};const search=button('Search errors');search.type='submit';form.append(field('Error ID (optional)',input),field('Level',level),search);
        const saveLevel=button('Save recording level',async()=>{
            if(saveLevel.disabled||!canMutate())return;
            const epoch=generation;saveLevel.disabled=true;
            try{await request('settings',{revision,minimumLevel:minimum.value});await load();}
            catch{if(current()&&epoch===generation){revision=undefined;status.textContent='Could not confirm the recording level change. Search errors to refresh settings before trying again.';}}
            finally{saveLevel.disabled=false;}
        });
        settings.append(saveLevel);
        function canMutate(){identityChanged();return current()&&panel.open&&revision!==undefined&&!busy;}
        const newer=button('Newer errors',()=>{skip=Math.max(0,skip-100);void load();});
        const older=button('Older errors',()=>{skip+=100;void load();});
        const clear=button('Clear selected errors',async()=>{
            if(clear.disabled||!canMutate())return;
            if(confirmation.value!=='CLEAR DIAGNOSTICS'){status.textContent='Type CLEAR DIAGNOSTICS to confirm clearing the selected records.';return;}
            const ids=[...list.querySelectorAll('input[data-diagnostic-id]:checked')].map(node=>node.dataset.diagnosticId);if(!ids.length){status.textContent='Select the records to clear.';return;}
            const epoch=generation;clear.disabled=true;try{await request('clear',{confirmation:confirmation.value,ids});confirmation.value='';await load();}catch{if(current()&&epoch===generation){revision=undefined;confirmation.value='';status.textContent='Could not confirm clearing the records. Search errors again before trying again.';}}finally{clear.disabled=false;}
        });
        const removeSelected=create('div');
        clear.dataset.tone='danger';
        removeSelected.append(field('Type CLEAR DIAGNOSTICS to clear selected errors',confirmation),clear);
        function resetSelection(){
            confirmation.value='';
            removeSelected.hidden=true;
            newer.hidden=newer.disabled=true;
            older.hidden=older.disabled=true;
        }
        resetSelection();
        panel.append(form,status,list,newer,older,removeSelected,settings);host.append(panel);
        panel.addEventListener('toggle',()=>{if(panel.open&&revision===undefined)void load();});
        const hide=()=>{active=false;generation++;busy=false;pendingLoad=false;for(const request of requests)request.abort();requests.clear();list.replaceChildren();resetSelection();revision=undefined;status.textContent='';};
        root.addEventListener('suite-diagnostics-hide',hide);root.addEventListener('suite-diagnostics-destroy',()=>{hide();window.removeEventListener('storage',identityChanged);window.removeEventListener('focus',identityChanged);});root.addEventListener('suite-diagnostics-show',()=>{const wasActive=active;active=true;identityChanged();if(panel.open&&!wasActive)void load();});
        function identityChanged(){const token=window.ApiClient?.accessToken?.();if(token===identityToken)return;identityToken=token;generation++;busy=false;pendingLoad=false;for(const request of requests)request.abort();requests.clear();list.replaceChildren();resetSelection();revision=undefined;skip=0;input.value='';level.value='';minimum.value='';settings.open=false;status.textContent='Your session changed. Reopen diagnostics with an administrator account.';}window.addEventListener('storage',identityChanged);window.addEventListener('focus',identityChanged);
    }
    const diagnosticMounts=new WeakMap();
    function mountDiagnostics(root,owner){
        owner=({discord:'discord-bridge'})[owner]||owner;
        const existing=diagnosticMounts.get(root);if(existing)return existing;
        if(!catalog.some(([id])=>id===owner)||!root.isConnected)return;
        const status=document.createElement('details');status.dataset.suiteStatus='';status.className='suiteCard';
        const caption=document.createElement('summary');caption.textContent=owner==='deletion-queue'?'Plugin status and scheduled tasks':'Plugin status';
        const badges=document.createElement('div');badges.dataset.suiteIntegrations='';status.append(caption,badges);
        if(owner==='deletion-queue'){const jobs=document.createElement('div');jobs.dataset.suiteJobs='';status.append(jobs);}
        const errors=document.createElement('div');errors.dataset.suiteErrors='';root.append(status,errors);
        statusWidgets(root,owner);diagnostics(root,owner);
        const dispose=()=>{root.dispatchEvent(new Event('suite-diagnostics-destroy'));diagnosticMounts.delete(root);status.remove();errors.remove();};
        diagnosticMounts.set(root,dispose);return dispose;
    }
    function localTabs(page){
        const settings=page.querySelector('[data-suite-settings]'),panel=page.querySelector('[data-suite-local-diagnostics]');if(!settings||!panel)return;
        if (page.dataset.managerId) {
            // Retain module-specific disclosures such as delivery history.
            panel.hidden = false;
            return;
        }
        const nav=document.createElement('nav');nav.className='suiteLocalTabs suiteSectionTabs';nav.setAttribute('role','tablist');nav.setAttribute('aria-label','Plugin sections');settings.before(nav);
        const panels=[settings,panel],tabs=['Settings','Diagnostics'].map(label=>{const tab=document.createElement('button');tab.type='button';tab.className='emby-button button-flat';tab.textContent=label;tab.setAttribute('role','tab');nav.append(tab);return tab;});
        let selected=0,dispose;
        function select(index,focus=false){
            selected=index;panels.forEach((node,i)=>{node.hidden=i!==index;tabs[i].tabIndex=i===index?0:-1;tabs[i].setAttribute('aria-selected',String(i===index));});
            if(index===1){dispose??=mountDiagnostics(panel,page.dataset.suitePlugin);panel.dispatchEvent(new Event('suite-diagnostics-show'));}
            else panel.dispatchEvent(new Event('suite-diagnostics-hide'));
            if(focus)tabs[index].focus();
        }
        tabs.forEach((tab,i)=>{
            const id='suite-'+page.dataset.suitePlugin+'-'+i;tab.id=id+'-tab';panels[i].id=id+'-panel';
            tab.setAttribute('aria-controls',panels[i].id);panels[i].setAttribute('role','tabpanel');panels[i].setAttribute('aria-labelledby',tab.id);
            tab.onclick=()=>select(i);tab.onkeydown=event=>{const next=event.key==='Home'?0:event.key==='End'?1:['ArrowLeft','ArrowRight'].includes(event.key)?1-i:null;if(next!==null){event.preventDefault();select(next,true);}};
        });
        page.addEventListener('viewhide',()=>panel.dispatchEvent(new Event('suite-diagnostics-hide')));
        page.addEventListener('viewshow',()=>select(selected));
        page.addEventListener('viewdestroy',()=>{dispose?.();dispose=undefined;});
        select(0);
    }
    const mounted = new WeakSet();
    function mount() {
        for (const root of document.querySelectorAll('.suiteAdmin')) {
            if (mounted.has(root)) continue; mounted.add(root);
            let session=window.ApiClient?.accessToken?.();
            const checkSession=()=>{
                const next=window.ApiClient?.accessToken?.();
                if(session===next)return;
                session=next;
                root.querySelector('.suiteRequestError')?.remove();
                root.dispatchEvent(new Event('suite-session-changed'));
            };
            window.addEventListener('focus',checkSession);
            window.addEventListener('storage',checkSession);
            root.addEventListener('viewshow',checkSession,true);
            root.addEventListener('viewdestroy',()=>{
                window.removeEventListener('focus',checkSession);
                window.removeEventListener('storage',checkSession);
            },{once:true});
            localTabs(root);
            const viewers=new WeakMap(),formatted=new WeakMap(),parts=new Set(),editPreviews=new Set();
            function showJson(pre){
                if(pre.dataset.suiteJsonSkip)return;
                const text=pre.textContent;if(viewers.get(pre)?.text===text)return;
                const language=pre.dataset.codeLanguage;
                if(language==='yaml'||language==='json'){
                    const key=language+'\n'+text;if(formatted.get(pre)===key)return;
                    formatted.set(pre,key);renderCode(pre,text,language);pre.tabIndex=0;
                    pre.setAttribute('aria-label',language.toUpperCase()+' report');
                    return;
                }
                let data,pretty;try{if(!text.trim()||text.length>2*1024*1024)throw Error();data=JSON.parse(text);try{pretty=text.length<=262144?formatJson(text):text;}catch{pretty=text;}}catch{
                    const previous=viewers.get(pre);if(previous){previous.tools.remove();previous.tree.remove();parts.delete(previous);viewers.delete(pre);}pre.hidden=false;
                    if(pre.firstElementChild?.tagName!=='CODE'&&text.trim()){const code=document.createElement('code');code.textContent=text;pre.replaceChildren(code);}return;
                }
                let state=viewers.get(pre);
                if(!state){const tools=document.createElement('div'),tree=document.createElement('div');tools.className='suiteCodeTools';tree.className='suiteJsonTree';pre.before(tools,tree);state={pre,tools,tree,mode:'tree'};viewers.set(pre,state);parts.add(state);}
                state.text=pretty;state.source=text;renderCode(pre,pretty,'json');const code=pre.firstElementChild;pre.tabIndex=0;pre.setAttribute('aria-label',pre.getAttribute('aria-label')||'JSON code');
                state.tools.replaceChildren();const treeButton=document.createElement('button'),codeButton=document.createElement('button'),copy=document.createElement('button');
                for(const [b,label]of [[treeButton,'Browse blocks'],[codeButton,'JSON code'],[copy,'Copy JSON']]){b.type='button';b.textContent=label;state.tools.append(b);}
                const change=mode=>{state.mode=mode;pre.hidden=mode!=='code';state.tree.hidden=mode!=='tree';treeButton.setAttribute('aria-pressed',String(mode==='tree'));codeButton.setAttribute('aria-pressed',String(mode==='code'));};
                treeButton.onclick=()=>change('tree');codeButton.onclick=()=>change('code');copy.onclick=async()=>{try{await navigator.clipboard.writeText(state.source);copy.textContent='Copied';}catch{change('code');const range=document.createRange();range.selectNodeContents(code);const selection=window.getSelection();selection.removeAllRanges();selection.addRange(range);copy.textContent='Select and copy JSON';}};
                jsonTree(state.tree,data);change(state.mode);
            }
            // Mirror only fixed enums. The native select owns keyboard input,
            // form validation, programmatic resets and disabled fieldsets.
            function choices(input) {
                if (input.classList.contains('suiteChoiceInput') || input.multiple ||
                    !window.CSS?.supports?.('selector(:has(option:checked))') ||
                    input.options.length < 2 || input.options.length > (input.id === 'jmSource' ? 5 : 3)) return;
                const track = document.createElement('span');
                track.className = 'suiteChoices';
                track.setAttribute('aria-hidden', 'true');
                track.style.setProperty('--count', input.options.length);
                for (const option of input.options) {
                    const item = document.createElement('span');
                    item.textContent = option.label;
                    item.onclick = event => {
                        event.preventDefault();
                        if (input.matches(':disabled') || option.disabled) return;
                        input.focus({preventScroll:true});
                        if (option.selected) return;
                        option.selected = true;
                        input.dispatchEvent(new Event('input', {bubbles:true}));
                        input.dispatchEvent(new Event('change', {bubbles:true}));
                    };
                    track.append(item);
                }
                input.after(track);
                input.classList.add('suiteChoiceInput');
            }
            function enhance(nodes) {
                const matching = selector => [...new Set(nodes.flatMap(node => [
                    ...(node.matches(selector) ? [node] : []), ...node.querySelectorAll(selector)
                ]))];
                // Only explicitly marked optional copy is collapsed. Never infer
                // that a warning, error or disabled-control reason is optional.
                for (const node of matching('[data-help-details]')) {
                    const panel=document.createElement('details'),summary=document.createElement('summary');
                    summary.textContent=node.getAttribute('data-help-details');node.removeAttribute('data-help-details');
                    panel.className='suiteExplanation';node.before(panel);panel.append(summary,node);
                }
                for(const button of matching('button:not([data-tone])')){const text=button.textContent.trim();if(/^(Delete|Remove|Disable|Revoke|Unlink|Deny)/.test(text))button.dataset.tone='danger';else if(/^(Save|Apply|Enable|Approve|Create)/.test(text))button.dataset.tone='success';}
                for(const state of parts)if(!root.contains(state.pre)){state.tools.remove();state.tree.remove();parts.delete(state);}
                for(const preview of editPreviews)if(!root.contains(preview))editPreviews.delete(preview);
                for (const node of matching('[data-help]')) {
                    const text = node.getAttribute('data-help'); node.removeAttribute('data-help');
                    const label = node.querySelector('label, legend') || node;
                    // Keep help buttons outside labels so they never toggle a checkbox.
                    if (node.matches('input, select, textarea')) (node.closest('label') || node).insertAdjacentElement('afterend', help(text));
                    else if (label !== node) label.insertAdjacentElement('afterend', help(text, 'About ' + label.textContent.trim()));
                    else node.append(help(text));
                }
                for (const node of matching('[data-help-for]')) {
                    const target = root.querySelector(node.getAttribute('data-help-for'));
                    if (!target) continue;
                    const anchor = target.closest('.inputContainer, .selectContainer, .checkboxContainer') || target;
                    const info = help(node.textContent, 'About ' + (target.labels?.[0]?.textContent.trim() || target.textContent.trim() || 'this setting'));
                    if (anchor.matches('button, label, input, select, textarea')) anchor.insertAdjacentElement('afterend', info); else anchor.append(info);
                    node.remove();
                }
                for (const input of matching('select:is([data-choices],#DefaultMode,#pspPlayerViewport,#bridgeEmbedKind,#dqRequestFilter,#dqAuthority)')) choices(input);
                for (const pre of matching('pre')) showJson(pre);
                for (const editor of matching('textarea[data-json]:not([data-code-ready])')) {
                    editor.dataset.codeReady = 'true'; editor.spellcheck = false;
                    const tools = document.createElement('div'), format = document.createElement('button'), result = document.createElement('span');
                    tools.className = 'suiteCodeTools'; format.type = 'button'; format.className = 'emby-button raised'; format.textContent = 'Format JSON'; result.setAttribute('role', 'status');
                    format.onclick = () => { try { if(editor.value.length>262144)throw RangeError();editor.value = formatJson(editor.value); editor.dispatchEvent(new Event('input', { bubbles: true })); result.textContent = 'Valid JSON'; } catch (error) { result.textContent = error instanceof SyntaxError?'Invalid JSON. Check quotes, commas and brackets.':'This draft is too large to format here.'; editor.focus(); } };
                    tools.append(format, result); editor.insertAdjacentElement('afterend', tools);
                    const preview=document.createElement('details'),summary=document.createElement('summary'),pre=document.createElement('pre');summary.textContent='Browse / highlight JSON draft';preview.append(summary,pre);tools.after(preview);editPreviews.add(preview);
                    const update=()=>{if(preview.open){try{JSON.parse(editor.value);pre.textContent=editor.value;}catch{pre.textContent='Invalid JSON draft. Formatting and browsing are available once its syntax is valid.';}}else pre.replaceChildren();};
                    editor.addEventListener('input',update);editor.addEventListener('suite-code-update',update);preview.addEventListener('toggle',update);
                }
            }
            const observer = new MutationObserver(records => {
                const changed = new Set();
                let removedElements = false;
                for (const record of records) {
                    for (const node of record.addedNodes) if (node.nodeType === 1 && root.contains(node)) changed.add(node);
                    for (const node of record.removedNodes) if (node.nodeType === 1) removedElements = true;
                    // A preview may replace only the text of an existing code block.
                    const pre = record.target.closest('pre');
                    if (pre && root.contains(pre)) changed.add(pre);
                }
                if (changed.size || removedElements) enhance([...changed].filter(node => !changed.has(node.parentElement)));
            });
            const start = () => { enhance([root]); observer.observe(root, { childList: true, subtree: true }); };
            const stop = () => { observer.disconnect(); for(const state of parts){state.tools.remove();state.tree.remove();state.pre.hidden=false;viewers.delete(state.pre);}parts.clear();for(const preview of editPreviews){preview.open=false;preview.querySelector('pre').replaceChildren();}for (const tip of root.querySelectorAll('.suiteHelpText')) tip.hidden = true; for (const button of root.querySelectorAll('.suiteHelpButton')) button.setAttribute('aria-expanded', 'false'); };
            root.addEventListener('viewshow', start); root.addEventListener('viewhide', stop); root.addEventListener('viewdestroy', stop); start();
        }
    }
    const failure=(body,response,message='Request failed. Check the current state before retrying.')=>{
        const nature=body?.error?.nature||body?.nature;
        const safe={validation:'Check your entries.',username:'Choose an available username.',authentication:'Sign in and complete verification.',authorization:'You do not have permission for this action.',expired:'This item or link has expired or is unavailable.',changed:'This item changed. Refresh and review it.',rate_limited:'Too many attempts. Try again later.',unavailable:'Service unavailable.',action_unavailable:'This action is unavailable.',uncertain:'Result unconfirmed. Check the current state before retrying.'};
        const id=body?.error?.errorId||body?.errorId||body?.data?.errorId||response?.headers?.get?.('X-Suite-Error-Id')||response?.getResponseHeader?.('X-Suite-Error-Id');
        return (Object.hasOwn(safe,nature)?safe[nature]:message)+(typeof id==='string'&&/^[a-f0-9-]{36}$/i.test(id)?' Error ID: '+id:'');
    };
    const reportError=(root,error)=>{const message=failure(error?.responseJSON||error,error);if(!message.includes('Error ID:')||!root?.isConnected)return;const status=root.querySelector('.suiteRequestError')||document.createElement('p');status.className='suiteRequestError';status.setAttribute('role','alert');status.textContent=message;(root.querySelector('.content-primary')||root).append(status);};
    function statusGlyph(tone) { const icon=document.createElement('span');icon.className='suiteStatusGlyph';icon.setAttribute('aria-hidden','true');icon.dataset.symbol={success:'✓',warning:'!',danger:'×',neutral:'•'}[tone]||'•';return icon; }
    function badge(text,tone='neutral') { const span=document.createElement('span');span.className='suiteStatusBadge';span.dataset.tone=tone;span.append(statusGlyph(tone),document.createTextNode(String(text??'—')));return span; }
    function preserveScroll(node) {
        const positions = [];
        for (let parent = node; parent; parent = parent.parentElement)
            if (parent.scrollTop || parent.scrollLeft) positions.push([parent, parent.scrollTop, parent.scrollLeft]);
        return () => {
            for (const [parent, top, left] of positions)
                if (parent.isConnected) { parent.scrollTop = top; parent.scrollLeft = left; }
        };
    }
    window.SuiteAdminUI = { mount, mountDiagnostics, help, failure, reportError, badge, guideContent, renderCode, preserveScroll }; mount();
})();
