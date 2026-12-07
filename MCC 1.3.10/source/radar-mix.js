// Per-key idle Radar rules have higher specificity than the prototype's beam rules.
// Give the active beam the same per-key scope, preserving its original colors/glow.
(() => {
  const style=document.createElement('style');style.id='mixedRadarStyles';
  style.textContent=`
    .keyboard .key.key-override.fx-radar.radar-head,.num-pad .key.key-override.fx-radar.radar-head{border-color:var(--keyColor)!important;background:var(--keyA12)!important;box-shadow:inset 0 0 0 1px var(--keyA82),0 0 var(--glow2) var(--keyA55)!important;opacity:1!important}
    .keyboard .key.key-override.fx-radar.radar-trail-1,.num-pad .key.key-override.fx-radar.radar-trail-1{border-color:var(--keyColor)!important;background:var(--keyA12)!important;box-shadow:inset 0 0 0 1px var(--keyA55),0 0 var(--glow) var(--keyA28)!important;opacity:.90!important}
    .keyboard .key.key-override.fx-radar.radar-trail-2,.num-pad .key.key-override.fx-radar.radar-trail-2{border-color:var(--keyA55)!important;background:rgba(255,255,255,.018)!important;box-shadow:inset 0 0 0 1px var(--keyA28),0 0 calc(var(--glow)*.45) var(--keyA28)!important;opacity:.72!important}
  `;
  document.head.appendChild(style);
})();
