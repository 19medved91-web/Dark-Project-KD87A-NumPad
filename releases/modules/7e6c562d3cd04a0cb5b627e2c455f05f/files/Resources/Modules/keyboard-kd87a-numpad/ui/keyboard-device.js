window.medvedKeyboardDevice = (() => {
  const page = `
    <section class="card medved-device-showcase keyboard-device-showcase" aria-labelledby="keyboard-device-title">
      <div class="medved-device-portrait keyboard-device-portrait">
        <div class="keyboard-device-pair">
          <svg class="keyboard-device-kd" viewBox="0 0 720 270" role="img" aria-label="Контур клавиатуры KD87A">
            <rect class="keyboard-device-shell" x="2" y="2" width="716" height="266" rx="15"/>
            <rect class="keyboard-device-rim" x="8" y="8" width="704" height="254" rx="11"/>
            <rect class="keyboard-device-cap" x="22" y="15" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="87" y="15" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="124" y="15" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="161" y="15" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="198" y="15" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="255" y="15" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="292" y="15" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="329" y="15" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="366" y="15" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="423" y="15" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="460" y="15" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="497" y="15" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="534" y="15" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="22" y="56" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="59" y="56" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="96" y="56" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="133" y="56" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="170" y="56" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="207" y="56" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="244" y="56" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="281" y="56" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="318" y="56" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="355" y="56" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="392" y="56" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="429" y="56" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="466" y="56" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="503" y="56" width="70" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="22" y="97" width="51" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="77" y="97" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="114" y="97" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="151" y="97" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="188" y="97" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="225" y="97" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="262" y="97" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="299" y="97" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="336" y="97" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="373" y="97" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="410" y="97" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="447" y="97" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="484" y="97" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="521" y="97" width="51" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="22" y="138" width="61" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="87" y="138" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="124" y="138" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="161" y="138" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="198" y="138" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="235" y="138" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="272" y="138" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="309" y="138" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="346" y="138" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="383" y="138" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="420" y="138" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="457" y="138" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="494" y="138" width="79" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="22" y="179" width="79" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="105" y="179" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="142" y="179" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="179" y="179" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="216" y="179" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="253" y="179" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="290" y="179" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="327" y="179" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="364" y="179" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="401" y="179" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="438" y="179" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="475" y="179" width="98" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="22" y="220" width="42" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="68" y="220" width="42" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="114" y="220" width="42" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="160" y="220" width="229" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="393" y="220" width="42" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="439" y="220" width="42" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="485" y="220" width="42" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="531" y="220" width="42" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="587" y="56" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="624" y="56" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="661" y="56" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="587" y="97" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="624" y="97" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="661" y="97" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="587" y="220" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="624" y="220" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="661" y="220" width="33" height="35" rx="4"/>
            <rect class="keyboard-device-cap" x="624" y="179" width="33" height="35" rx="4"/>
            <circle class="keyboard-device-knob" cx="605" cy="32.5" r="17.5"/>
            <path class="keyboard-device-marks" d="M596 26v13m4-16v19m5-20v21m5-20v19m4-16v13"/>
            <rect class="keyboard-device-lcd" x="628" y="15" width="70" height="35" rx="4"/>
            <path class="keyboard-device-marks" d="M637 25h19m11 14h21m-21 4h21"/>
          </svg>
          <svg class="keyboard-device-num" viewBox="0 0 170 270" role="img" aria-label="Контур цифрового блока NumPad" hidden>
            <rect class="keyboard-device-shell" x="2" y="2" width="166" height="266" rx="14"/>
            <rect class="keyboard-device-rim" x="6" y="6" width="158" height="258" rx="10"/>
            <rect class="keyboard-device-cap" x="10" y="10" width="33" height="38.33" rx="4"/>
            <rect class="keyboard-device-cap" x="48.5" y="10" width="33" height="38.33" rx="4"/>
            <rect class="keyboard-device-cap" x="87" y="10" width="33" height="38.33" rx="4"/>
            <rect class="keyboard-device-cap" x="125.5" y="10" width="33" height="38.33" rx="4"/>
            <rect class="keyboard-device-cap" x="10" y="52.33" width="33" height="38.33" rx="4"/>
            <rect class="keyboard-device-cap" x="48.5" y="52.33" width="33" height="38.33" rx="4"/>
            <rect class="keyboard-device-cap" x="87" y="52.33" width="33" height="38.33" rx="4"/>
            <rect class="keyboard-device-cap" x="125.5" y="52.33" width="33" height="38.33" rx="4"/>
            <rect class="keyboard-device-cap" x="10" y="94.67" width="33" height="38.33" rx="4"/>
            <rect class="keyboard-device-cap" x="48.5" y="94.67" width="33" height="38.33" rx="4"/>
            <rect class="keyboard-device-cap" x="87" y="94.67" width="33" height="38.33" rx="4"/>
            <rect class="keyboard-device-cap" x="125.5" y="94.67" width="33" height="80.67" rx="4"/>
            <rect class="keyboard-device-cap" x="10" y="137" width="33" height="38.33" rx="4"/>
            <rect class="keyboard-device-cap" x="48.5" y="137" width="33" height="38.33" rx="4"/>
            <rect class="keyboard-device-cap" x="87" y="137" width="33" height="38.33" rx="4"/>
            <rect class="keyboard-device-cap" x="10" y="179.33" width="33" height="38.33" rx="4"/>
            <rect class="keyboard-device-cap" x="48.5" y="179.33" width="33" height="38.33" rx="4"/>
            <rect class="keyboard-device-cap" x="87" y="179.33" width="33" height="38.33" rx="4"/>
            <rect class="keyboard-device-cap" x="125.5" y="179.33" width="33" height="80.67" rx="4"/>
            <rect class="keyboard-device-cap" x="10" y="221.67" width="73" height="38.33" rx="4"/>
            <rect class="keyboard-device-cap" x="87" y="221.67" width="33" height="38.33" rx="4"/>
            <path class="keyboard-device-marks" d="M23 23l8 6-8 6Zm39 0-7 6 7 6m5-12v12m26-12 7 6-7 6m11-12v12m27-9h4l4-4v12l-4-4h-4Zm13-5 5 6m0-6-5 6"/>
          </svg>
        </div>
      </div>
      <div class="medved-device-details keyboard-device-details">
        <h3 id="keyboard-device-title">KD87A</h3>
      </div>
    </section>`;

  function render({kd, num, numSide} = state) {
    const host = document.getElementById('keyboardDeviceView');
    if (!host) return;
    if (!host.firstElementChild) {
      host.innerHTML = page;
      host.querySelector('.keyboard-device-details').append(window.medvedIdleLighting('kd'));
    }
    const pair = host.querySelector('.keyboard-device-pair');
    pair.dataset.numSide = numSide === 'left' ? 'left' : 'right';
    pair.querySelector('.keyboard-device-kd').toggleAttribute('hidden', !kd && !!num);
    pair.querySelector('.keyboard-device-num').toggleAttribute('hidden', !num);
    host.querySelector('#keyboard-device-title').textContent = num ? (kd ? 'KD87A + NumPad' : 'NumPad') : 'KD87A';
  }

  return {render, update: render};
})();
