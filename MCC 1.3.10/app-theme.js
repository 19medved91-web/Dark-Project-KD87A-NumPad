// Application appearance only. No lighting, display-theme or device commands.
(() => {
  'use strict';
  state.appTheme=state.appTheme==='light'?'light':'dark';
  state.syncAppThemeWithWindows=state.syncAppThemeWithWindows===true;
  const systemTheme=window.matchMedia('(prefers-color-scheme: light)');
  const root=document.documentElement;
  const headerToggle=document.getElementById('trialThemeToggle');

  function resolvedTheme(){
    return state.syncAppThemeWithWindows?(systemTheme.matches?'light':'dark'):state.appTheme;
  }
  function paint(){
    const theme=resolvedTheme(),sync=state.syncAppThemeWithWindows;
    headerToggle.querySelector('span').textContent=theme==='light'?'Тёмная тема':'Светлая тема';
    const card=document.getElementById('applicationAppearanceCard');
    if(!card)return;
    for(const button of card.querySelectorAll('[data-app-theme]')){
      const active=button.dataset.appTheme===theme;
      button.classList.toggle('active',active);
      button.setAttribute('aria-pressed',String(active));
      button.disabled=sync;
    }
    const toggle=card.querySelector('#syncAppThemeWithWindows');
    toggle.classList.toggle('on',sync);
    toggle.setAttribute('aria-checked',String(sync));
    card.querySelector('#appThemeStatus').textContent=sync
      ?'Тема определяется Windows. Сейчас используется '+(theme==='light'?'светлая':'тёмная')+' тема.'
      :'Тема выбрана вручную и сохраняется после закрытия приложения.';
  }
  function apply(){
    const theme=resolvedTheme();
    if(root.dataset.theme!==theme){root.dataset.theme=theme;window.dispatchEvent(new Event('medved-app-theme-changed'));}
    paint();
  }
  function remember(){
    apply();
    window.__desktop.persist();
  }
  function controls(){
    const version=document.getElementById('applicationVersionLabel')?.closest('.card');
    if(!version||document.getElementById('applicationAppearanceCard')){paint();return;}
    const card=document.createElement('div');
    card.id='applicationAppearanceCard';card.className='card span12';
    card.innerHTML=`<h3>Оформление</h3>
      <div class="setting"><span>Тема приложения</span><div class="choice" role="group" aria-label="Тема приложения">
        <button type="button" class="btn" data-app-theme="dark">Тёмная</button>
        <button type="button" class="btn" data-app-theme="light">Светлая</button>
      </div></div>
      <div class="setting"><span>Синхронизировать с Windows</span>
        <button type="button" class="switch" id="syncAppThemeWithWindows" role="switch" aria-checked="false" aria-label="Синхронизировать тему приложения с Windows"></button>
      </div><p class="hint" id="appThemeStatus" role="status"></p>`;
    version.before(card);
    for(const button of card.querySelectorAll('[data-app-theme]'))button.onclick=()=>{
      if(state.syncAppThemeWithWindows)return;
      state.appTheme=button.dataset.appTheme;remember();
    };
    card.querySelector('#syncAppThemeWithWindows').onclick=()=>{
      state.syncAppThemeWithWindows=!state.syncAppThemeWithWindows;remember();
    };
    paint();
  }
  const render=renderView;
  headerToggle.addEventListener('click',()=>{
    const next=resolvedTheme()==='light'?'dark':'light';
    state.syncAppThemeWithWindows=false;
    state.appTheme=next;
    remember();
  });
  renderView=function(view){render(view);if(view==='settings')controls();};
  const changed=()=>{if(state.syncAppThemeWithWindows)apply();};
  if(systemTheme.addEventListener)systemTheme.addEventListener('change',changed);
  else systemTheme.addListener(changed);
  document.addEventListener('visibilitychange',()=>{if(!document.hidden)changed();});
  window.__medvedAppTheme={get theme(){return resolvedTheme();},get sync(){return state.syncAppThemeWithWindows;}};
  apply();
  if(state.view==='settings')controls();
})();
