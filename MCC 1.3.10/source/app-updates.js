(() => {
  'use strict';
  const previousRender=renderView;
  const native=(action,extra={})=>window.chrome?.webview?.postMessage({command:'softwareUpdates',action,...extra});
  const checkUpdates=()=>native('check');
  const firmwareTargets=[
    {key:'kd-gam',status:'kdGam',name:'KD87A GAM'},
    {key:'kd-gms',status:'kdGms',name:'KD87A GMS'},
    {key:'gam',status:'gam',name:'NumPad GAM'},
    {key:'gms',status:'gms',name:'NumPad GMS'}
  ];
  const releaseNotes=[
    ['07.12.2026 · 1.3.10',[
      ['Исправлено переподключение клавиатуры при её смене. Улучшены запуск Центра и открытие окна из трея.']
    ]],
    ['05.12.2026 · 1.3.7',[
      ['Исправлена работа в windows 10'],
      ['Исправлена синхронизация подсветки KD87A и NumPad. На GAM переключение динамического освещения Windows больше не разрывает соединение пары. На GAM и GMS при одинаковых настройках „Волны“ NumPad сохраняет свои цвета и движется в такт с клавиатурой.'],
        ['Синхронизация KD87A и NumPad.','Теперь при включённом переключателе «Синхронизировать подсветку» можно задать клавишам NumPad свои цвета. Индивидуальная раскраска сохраняется отдельно для каждого устройства, а эффекты второго слоя продолжают переходить между ними.'],
      ['Применение подсветки.','Во всех трёх профилях можно менять цвет или эффект и снова нажимать «Применить» без перезапуска Центра. При выключенной синхронизации кнопка сохраняет изменения NumPad без предварительного выбора устройства мышью. Если устройство не подтвердило запись, изменения сохраняются для повторной попытки.'],
      ['Второй слой.','Исправлен переход эффектов между KD87A и NumPad в обоих направлениях. «Сияние» охватывает нижний ряд, а «Рябь» проходит границу без лишнего шага задержки. Предпросмотр учитывает положение NumPad слева или справа.'],
      ['Включение и выключение подсветки.','При включённой синхронизации Центр передаёт на NumPad команду включения и выключения подсветки с клавиатуры через Fn. Доработано отключение подсветки при полном выходе из приложения.'],
      ['Запуск и масштаб окна.','Исправлено отображение подсветки, когда клавиатура ещё не подтвердила свой профиль. Размер окна при запуске учитывает разрешение монитора и масштаб Windows.'],
      ['Обновления.','В настройках можно включить или отключить автоматическую проверку обновлений ПО и прошивок. Ручная проверка доступна в обоих случаях.']
    ]],
    ['04.12.2026 · 1.2.32',[
      ['Исправлено управление динамическим освещением Windows. При включённой синхронизации выбранные цвет и эффект применяются к KD87A и NumPad одним действием. Каждое устройство также можно настроить отдельно.'],
      ['В профилях I, II и III Центр запоминает цвет, яркость и скорость каждого эффекта. При возврате к эффекту его настройки восстанавливаются.'],
      ['NumPad сохраняет применённую подсветку в выбранном профиле, в том числе при синхронизации с KD87A. После переподключения этот профиль восстанавливается.'],
      ['Исправлена передача второго слоя с KD87A на NumPad после паузы в трее. Эффект передаётся с первого нажатия, без постоянного опроса устройств.'],
      ['Исправлены случаи, когда кнопки «Применить» и «Прошить» оставались неактивными до перезапуска Центра.'],
      ['Исправлена проверка сохранённых профилей двухслойной подсветки, из-за которой могло прерываться обновление прошивки NumPad.'],
      ['Доработана синхронизация подсветки KD87A и NumPad после нажатия „Применить“. Улучшено определение версий прошивок KD87A и NumPad. Центр подбирает обновления для подключённой модели и её канала — beta или stable.'],
      ['Фикс синхронизации подсветки в режиме динамическая подсветка для Windows; Добавлен ряд функциональных кнопок во вкладке переназначить. Другие изменения'],
      ['В разделе «Переназначение клавиш» NumPad автоматически появляется при подключении и исчезает при отключении.'],
      ['Улучшена синхронизация подсветки KD87A и NumPad при переключении динамического освещения Windows, переподключении устройств и выходе ПК из сна.'],
      ['Исправлено восстановление окна из трея.']
    ]],
    ['03.12.2026 · 1.2.1',[
      ['Исправлено масштабирование интерфейса.'],
      ['Обновлён дизайн.','Проведена оптимизация приложения.'],
      ['Обновлён интерфейс Центра управления.','В разделе «Экран» доступны настройки выбранной темы. На широком экране они расположены в две колонки под предпросмотром. Изменения сразу видны в предпросмотре.']
    ]],
    ['02.12.2026',[
      ['Обновления ПО.','Исправлено подключение к GitHub при запуске Центра управления. Уведомление о новом выпуске с GitHub работает при недоступном Яндекс.Диске.'],
      ['Предпросмотр подсветки.','Снижена нагрузка на процессор в открытом окне. Частота анимации осталась 60 кадров/с.'],
      ['Работа в трее.','Предпросмотр останавливается при сворачивании. Сокращены обновления скрытого окна и повторные проверки при серии общих USB-уведомлений.'],
      ['Стабильность.','Исправлена ложная ошибка при отключении NumPad во время восстановления его собственного профиля.']
    ]],
    ['01.12.2026',[
      ['Подсветка.','Доработана «Волна» с плавным изменением яркости от 0 до 100%. Для «Радара», «Пульсации», «Звёзд» и «Змейки» можно выбрать цвет фона или режим «Все цвета» и отдельно настроить яркость фона.'],
      ['Интерактивный слой.','Добавлены «Сияние», «Запуск» и «Рябь». Яркость и скорость реакции на нажатие можно настроить отдельно или связать с основным слоем. Центр считывает активный профиль подсветки с подключённых устройств.'],
      ['Синхронизация KD87A и NumPad.','Двухслойная подсветка поддерживается на совместимых GAM и GMS. Положение NumPad выбирается на главной странице. Волны от нажатий продолжаются между устройствами в обе стороны. При запуске, выходе из сна и изменении состава пары синхронизация выполняется один раз. При отключении KD87A NumPad возвращается к собственному профилю.'],
      ['Яркость KD87A и NumPad.','Исправлена синхронизация яркости. При включённой синхронизации NumPad повторяет яркость KD87A после изменения сочетанием Fn или ползунком в Центре управления.'],
      ['Обновление ПО.','Кнопка проверки обновлений ПО доступна во время фоновой проверки каталогов прошивок.'],
      ['Установка обновлений.','После загрузки Центр проверяет файлы и завершает установку локально. Для защищённой папки Windows запрашивает разрешение.'],
      ['Источники обновлений.','Пакет, найденный на GitHub, загружается с GitHub. Яндекс.Диск остаётся резервным каталогом для поиска обновлений.'],
      ['Профили KD87A и NumPad.','При смене или сохранении активного профиля KD87A NumPad получает новую сцену. В списке устройств отображается подтверждённый эффект пары. Яркость, скорость и включение подсветки передаются вместе с изменением параметров.'],
      ['Что нового.','Если обновлённый Центр управления запустился в трее, список изменений открывается при первом показе окна.'],
      ['Оптимизация.','В трее Центр обрабатывает нажатия пары без подготовки событий для экранной клавиатуры. При изменении размера окна пересчёт схемы клавиатуры выполняется один раз за кадр.'],
      ['Клавиши Fn.','Команды сгруппированы по назначению и получили значки. Добавлены команды запуска приложений и управления браузером. Для записи новых назначений нужна прошивка с их поддержкой.'],
      ['Обновления и магазин.','Внесены изменения в организацию магазина.'],
      ['Каталог игр.','Центр управления загружает игры с GitHub. Яндекс.Диск доступен как резервный источник.'],
      ['Интерфейс и запуск.','Светлая тема стала молочной. Кнопка «Посмотреть изменения» перенесена в настройки. Улучшено восстановление интерфейса после сбоя при запуске. В сборке для обновления сворачивание в трей включено по умолчанию, а сохранённый выбор пользователя учитывается.']
    ]],
    ['28.11.2026',[
      ['Определение KD87A и каталог прошивок','Центр управления читает JEDEC у KD87A GAM и GMS, если прошивка поддерживает эту команду. В каталоге прошивок KD87A и NumPad автоматически появляются новые версии и опубликованные для них описания'],
      ['Работа в трее','Когда окно свёрнуто, Центр управления больше не обрабатывает нажатия для экранной клавиатуры. Снижена нагрузка на процессор при синхронизации подсветки KD87A и NumPad'],
      ['Список изменений','Окно стало шире. Крестик закрытия в правом верхнем углу остаётся на месте при прокрутке.'],
      ['NumPad GAM','Версия stable 1.4 отображается для подключённого NumPad и выбранного файла прошивки.'],
      ['Стабильность','Исправлены загрузка библиотек WebView2 и открытие диалогов. После сбоя интерфейса Центр управления можно перезапустить из окна.'],
      ['Подсветка','Ускорен выбор цвета. Предпросмотр учитывает управление подсветкой Windows отдельно для KD87A и NumPad.'],
      ['NumPad GMS','В разделе «Прошивка» отображается номер установленной бета-версии NumPad GMS. Номер берётся из данных устройства.'],
      ['Подсветка','Исправлена проблема синхронизации подсветки.'],
      ['Мелкие улучшения работы','Исправление багов']
    ]],
    ['26.11.2026',[
      ['KD87A stable 1.5','Центр управления распознаёт stable 1.5 для GAM и GMS и показывает описание каждой прошивки в её каталоге.'],
      ['Клавиши Fn','Команды сгруппированы по назначению. В блок «Звук и медиа» добавлены «Предыдущий трек», «Следующий трек» и «Стоп». Для записи новых команд нужна прошивка KD с их поддержкой.'],
      ['Что нового','Список изменений открывается в настройках кнопкой «Посмотреть изменения» в разделе «Обновления ПО».'],
      ['Интерактивная подсветка','В предпросмотре новые нажатия не прерывают предыдущие волны «Креста» и «Капли».'],
      ['Определение KD87A','Кнопка «Определить» возвращает автоматический режим и показывает ревизию и версию прошивки GAM или GMS. Строка «Внешняя Flash» убрана.'],
      ['Полная очистка KD87A','Исправлена ручная очистка GMS с памятью PUYA. Для двух ревизий используются отдельные служебные образы. Если модель в BOOT неизвестна, приложение запрашивает её перед стиранием. Диагностика ошибок сохраняется в Data.'],
      ['Каталоги прошивок','Кнопка «Выбрать образ» открывает каталог Яндекс Диска для выбранной модели, сохранённые образы и выбор файла на ПК. Для KD87A и NumPad доступны отдельные кнопки загрузки и папки GAM и GMS.'],
      ['Обновления устройств','Приложение предлагает более новую версию для подключённой и подтверждённой модели. После прошивки предложение пересчитывается, когда устройство возвращается в рабочий режим.'],
      ['Описание прошивок','В каталоге есть краткие списки изменений stable 1.4 для KD87A и NumPad в ревизиях GAM и GMS. Сохраняются описания KD87A stable 1.3 и NumPad GAM stable 1.2.']
    ]],
    ['17.11.2026',[
      ['Описание прошивок','Для GAM stable 1.2 указаны восстановление штатного входа в BOOT и поддержка калькулятора.'],
      ['Темы оформления','Добавлены светлая и графитовая тёмная темы. Выбор темы и синхронизация с Windows доступны в настройках.'],
      ['Интерфейс','Шапка, схемы KD87A и NumPad во всех разделах и выбор GAM/GMS оформлены в выбранной теме.'],
      ['Прошивка','Управление KD87A, GAM и GMS вынесено в отдельную вкладку. Добавлено автоопределение модели NumPad. Настройки открываются шестерёнкой.'],
      ['NumPad','Добавлено распознавание GAM stable 1.2 и её нового имени в каталоге прошивок.'],
      ['Уведомления','Уведомление об обновлении можно закрыть. Оно снова появляется при следующем открытии приложения.']
    ]],
    ['14.11.2026',[
      ['Каталог прошивок','Образы KD87A, GAM и GMS скачиваются в FIRMWARE. Сохранённые версии выбираются отдельно, рядом с ними видны краткие описания.'],
      ['Установка игр','В ПО видны проценты подготовки памяти и записи игры на KD.'],
      ['Интерфейс','Статусы прошивки и обновлений меняются без пересоздания кнопок.']
    ]],
    ['13.11.2026',[
      ['Обновление ПО','После обновления ярлык открывает новую версию.'],
      ['Каталог игр','Игры скачиваются в GAMES. Повторная загрузка заменяет файл. Установка на KD запускается отдельной кнопкой.'],
      ['Уведомления','Напоминание о новой прошивке остаётся до подтверждения её версии устройством. Список изменений открывается после обновления ПО.']
    ]]
  ];
  let snapshot={checking:false,downloading:false,waiting:false,available:false,version:'',message:'',firmwareDownloading:false,firmwareMessage:'',kdGam:{},kdGms:{},gam:{},gms:{}};
  let lastAppOffer='',appNoticeOpen=false,dismissedNotice='',lastRecording=null,preparingClose=false,releaseNotesClosed=false;
  const busy=()=>snapshot.checking||snapshot.downloading||snapshot.waiting;
  const firmwareOffers=()=>firmwareTargets.filter(firmware=>snapshot[firmware.status]?.available===true&&snapshot[firmware.status].version);
  const firmwareLabel=firmware=>{
    const version=snapshot[firmware.status].version;
    return firmware.name+' · '+version.replace(/^GMS\s+/i,'');
  };
  function badge(button,available,version){
    let mark=button.querySelector('.software-update-dot');
    if(!available){mark?.remove();return;}
    if(!mark){
      mark=document.createElement('span');mark.className='software-update-dot';mark.textContent=' ●';
      button.appendChild(mark);
    }
    const label='Доступна новая версия '+version;
    if(mark.getAttribute('aria-label')!==label)mark.setAttribute('aria-label',label);
  }
  function updateStatus(node,text){
    if(!node)return;
    if(node.textContent!==text)node.textContent=text;
    node.hidden=!text;
  }
  function appendInstallButton(parent){
    const row=document.createElement('div');
    row.className='choice';
    const install=document.createElement('button');
    install.className='btn';
    install.type='button';
    install.textContent='Установить';
    install.dataset.updateAction='app';
    install.disabled=busy();
    install.onclick=()=>native('install',{version:snapshot.version});
    row.appendChild(install);
    parent.appendChild(row);
  }
  function firmwareCatalogButton(firmware){
    const button=document.createElement('button');
    button.className='btn';
    button.type='button';
    button.textContent='Скачать прошивку '+firmware.name;
    button.dataset.updateAction=firmware.key;
    button.disabled=snapshot.firmwareDownloading===true;
    button.onclick=()=>window.openFirmwareCatalog?.(firmware.key,true);
    return button;
  }
  function refreshNotice(show){
    if(show)dismissedNotice='';
    const appVersion=snapshot.available?snapshot.version:'';
    if(appVersion!==lastAppOffer||show)appNoticeOpen=!!appVersion;
    lastAppOffer=appVersion;
    const firmware=firmwareOffers();
    const showApp=appNoticeOpen&&!!appVersion;
    const signature=JSON.stringify([showApp?appVersion:'',...firmware.map(f=>[firmwareLabel(f),snapshot[f.status].description||''])]);
    let panel=document.getElementById('softwareUpdateNotice');
    if(dismissedNotice===signature||!showApp&&!firmware.length){
      panel?.remove();
      return false;
    }
    if(!panel){
      panel=document.createElement('div');
      panel.id='softwareUpdateNotice';
      panel.className='card';
      document.body.appendChild(panel);
    }
    if(panel.dataset.offerKeys!==signature){
      panel.replaceChildren();
      const close=document.createElement('button');
      close.className='btn';
      close.type='button';
      close.textContent='×';
      close.title='Закрыть уведомление об обновлениях';
      close.setAttribute('aria-label',close.title);
      close.style.cssText='float:right;padding:2px 9px';
      close.onclick=()=>{dismissedNotice=signature;refreshNotice(false);};
      panel.appendChild(close);
      if(showApp){
        const title=document.createElement('h3');
        title.textContent='Доступно обновление ПО '+appVersion;
        const note=document.createElement('p');
        note.className='small';
        note.textContent='При обновлении будут удалены прежние настройки Центра управления.';
        panel.append(title,note);
        appendInstallButton(panel);
      }
      if(firmware.length){
        const title=document.createElement('h3');
        title.textContent=firmware.length===1?'Доступна новая прошивка':'Доступны новые прошивки';
        panel.appendChild(title);
        for(const offer of firmware){
          const version=document.createElement('p');
          version.textContent=firmwareLabel(offer);
          panel.appendChild(version);
          const notes=snapshot[offer.status].description;
          if(notes){
            const heading=document.createElement('strong');
            heading.textContent='Что нового';
            const body=document.createElement('p');
            body.className='firmware-file-description';body.textContent=notes;
            panel.append(heading,body);
          }
          panel.appendChild(firmwareCatalogButton(offer));
        }
        const status=document.createElement('p');
        status.className='small';
        status.dataset.firmwareStatus='';
        panel.appendChild(status);
      }
      if(showApp){
        const status=document.createElement('p');
        status.className='small';
        status.dataset.softwareStatus='';
        status.setAttribute('role','status');
        panel.appendChild(status);
      }
      panel.dataset.offerKeys=signature;
    }
    for(const button of panel.querySelectorAll('[data-update-action]')){
      button.disabled=button.dataset.updateAction==='app'?busy():snapshot.firmwareDownloading===true;
    }
    updateStatus(panel.querySelector('[data-firmware-status]'),snapshot.firmwareMessage||'');
    updateStatus(panel.querySelector('[data-software-status]'),snapshot.message||'');
    return true;
  }
  function showReleaseNotes(manual=false){
    if(document.getElementById('softwareReleaseNotes')||(!manual&&(document.hidden||!snapshot.releaseNotes||releaseNotesClosed)))return;
    const dialog=document.createElement('dialog');
    dialog.id='softwareReleaseNotes';dialog.className='card';dialog.setAttribute('aria-labelledby','softwareReleaseNotesTitle');
    const title=document.createElement('h3');
    const version=snapshot.currentVersion||document.querySelector('meta[name="medved-build"]').content;
    title.id='softwareReleaseNotesTitle';title.textContent='Что нового в версии '+version;
    title.tabIndex=-1;title.setAttribute('autofocus','');
    const close=document.createElement('button');
    close.className='fn-modal-close';close.type='button';close.textContent='×';
    close.title='Закрыть список изменений';close.setAttribute('aria-label',close.title);
    close.onclick=()=>dialog.close();
    const header=document.createElement('header');
    header.append(title,close);
    const list=document.createElement('div');
    list.className='release-notes-list';list.tabIndex=0;
    list.setAttribute('role','region');list.setAttribute('aria-label','Список изменений');
    dialog.append(header,list);
    for(const [date,changes] of releaseNotes){
      const heading=document.createElement('h4');
      heading.textContent=date;
      const table=document.createElement('table');
      table.setAttribute('aria-label',date);
      const rows=table.createTBody();
      for(const [feature,detail] of changes){
        const row=rows.insertRow();
        const label=document.createElement('th');label.scope='row';label.textContent=feature;row.appendChild(label);
        if(detail)row.insertCell().textContent=detail;
        else label.colSpan=2;
      }
      list.append(heading,table);
    }
    dialog.addEventListener('close',()=>{
      dialog.remove();
      if(snapshot.releaseNotes&&!releaseNotesClosed){
        releaseNotesClosed=true;
        native('dismissReleaseNotes');
      }
    },{once:true});
    document.body.appendChild(dialog);dialog.showModal();
  }

  function createUpdatesCard(grid,firmwarePage){
    const card=document.createElement('div');card.id=firmwarePage?'firmwareUpdatesCard':'appUpdatesCard';card.className='card span12';
    const title=document.createElement('h3');title.textContent=firmwarePage?'Обновления прошивок':'Обновления ПО';card.appendChild(title);
    if(firmwarePage){
      const row=document.createElement('div');row.className='choice';row.style.flexWrap='wrap';
      for(const firmware of firmwareTargets)row.appendChild(firmwareCatalogButton(firmware));
      card.appendChild(row);
    }else{
      const row=document.createElement('div');row.className='setting';
      const label=document.createElement('span');label.id='automaticUpdatesLabel';
      label.textContent='Автоматически проверять обновления ПО и прошивок';
      const toggle=document.createElement('button');toggle.type='button';toggle.className='switch';toggle.id='automaticUpdateChecks';
      toggle.setAttribute('role','switch');toggle.setAttribute('aria-labelledby',label.id);
      toggle.onclick=()=>{
        state.automaticUpdateChecks=!state.automaticUpdateChecks;
        native('automatic',{enabled:state.automaticUpdateChecks});
        window.__desktop.persist();
        paint();
      };
      row.append(label,toggle);card.appendChild(row);
      const notes=document.createElement('button');
      notes.id='releaseNotesBtn';notes.className='btn';notes.type='button';
      notes.textContent='Посмотреть изменения';notes.setAttribute('aria-haspopup','dialog');
      notes.onclick=()=>showReleaseNotes(true);
      card.appendChild(notes);
    }
    const schedule=document.createElement('p');schedule.className='small';schedule.dataset.status='schedule';
    card.appendChild(schedule);
    function status(key,small=true){
      const node=document.createElement('p');node.dataset.status=key;
      if(small)node.className='small';
      card.appendChild(node);
    }
    if(firmwarePage){
      status('firmware');
      for(const firmware of firmwareTargets)status(firmware.key);
    }else{
      status('app');status('version',false);
      appendInstallButton(card);
    }
    grid.appendChild(card);
    return card;
  }

  function paint(){
    const header=document.getElementById('softwareUpdateBtn');
    const firmware=firmwareOffers();
    const firmwareVersions=firmware.map(firmwareLabel).join(', ');
    if(header){
      header.disabled=snapshot.downloading||snapshot.waiting;
      header.title=snapshot.available?'Доступна версия '+snapshot.version:'Проверить обновления ПО';
      header.onclick=checkUpdates;
      badge(header,snapshot.available,snapshot.version);
    }
    const firmwareTab=document.querySelector('.nav[data-view="firmware"]');
    if(firmwareTab)badge(firmwareTab,firmware.length>0,firmwareVersions);
    if(state.view!=='settings'&&state.view!=='firmware')return;
    const grid=document.querySelector('#viewBody .view-grid');if(!grid)return;
    const firmwarePage=state.view==='firmware';
    const card=document.getElementById(firmwarePage?'firmwareUpdatesCard':'appUpdatesCard')||createUpdatesCard(grid,firmwarePage);
    card.querySelector('[data-status="schedule"]').textContent=(state.automaticUpdateChecks
      ?'Автоматическая проверка при запуске и ежедневно в 13:00.'
      :'Автоматическая проверка выключена.')+(firmwarePage?'':' Загрузка ПО начинается после нажатия «Установить».');
    if(firmwarePage){
      for(const firmware of firmwareTargets){
        const button=card.querySelector('[data-update-action="'+firmware.key+'"]');
        if(!button)continue;
        const status=snapshot[firmware.status];
        const available=status?.available===true,version=status?.version||'';
        button.disabled=snapshot.firmwareDownloading===true;
        button.title=available?'Доступна новая версия '+version:'';
        badge(button,available,version);
        updateStatus(card.querySelector('[data-status="'+firmware.key+'"]'),status?.error?firmware.name+': '+status.error:'');
      }
      updateStatus(card.querySelector('[data-status="firmware"]'),snapshot.firmwareMessage||'');
      return;
    }
    const toggle=card.querySelector('#automaticUpdateChecks');
    toggle.classList.toggle('on',state.automaticUpdateChecks);
    toggle.setAttribute('aria-checked',String(state.automaticUpdateChecks));
    toggle.disabled=!window.__desktop?.canSaveData;
    updateStatus(card.querySelector('[data-status="app"]'),snapshot.message||'');
    updateStatus(card.querySelector('[data-status="version"]'),snapshot.available?'Доступна версия ПО '+snapshot.version:'');
    const install=card.querySelector('[data-update-action="app"]');
    if(install){install.parentElement.hidden=!snapshot.available;install.disabled=busy();}
  }
  window.__nativeSoftwareUpdates=(next,show=false)=>{
    if(!next||typeof next.available!=='boolean'||typeof next.version!=='string')return;
    snapshot=next;paint();
    refreshNotice(show);
    showReleaseNotes();
    if(show&&!snapshot.available&&snapshot.message&&typeof toast==='function')toast(snapshot.message);
  };
  window.__softwareUpdateWindowOpened=()=>{refreshNotice(true);showReleaseNotes();};
  document.addEventListener('visibilitychange',()=>{if(!document.hidden)showReleaseNotes();});
  window.__softwareUpdatePrepareClose=()=>{
    const recording=!!state.macroRecording,canSave=!!window.__desktop?.canSaveData;
    if(recording||!canSave)return {recording,canSave,data:null};
    preparingClose=true;
    return {recording:false,canSave:true,data:window.__desktop.exportData()};
  };
  window.__softwareUpdateCancelClose=()=>{preparingClose=false;};
  function reportActivity(){const recording=!!state.macroRecording;if(recording===lastRecording)return;lastRecording=recording;native('activity',{recording});}
  renderView=function(view){previousRender(view);paint();};
  // Install these wrappers after the remaining synchronous modules have defined
  // the final recorder functions. Only real recording transitions are sent.
  Promise.resolve().then(()=>{
    const toggle=toggleMacroRecording,stop=stopMacroRecording;
    toggleMacroRecording=function(...args){if(preparingClose){toast('Подготовка обновления ПО…');return;}try{return toggle.apply(this,args);}finally{reportActivity();}};
    stopMacroRecording=function(...args){try{return stop.apply(this,args);}finally{reportActivity();}};
    const recordButton=document.getElementById('recMacro');if(recordButton)recordButton.onclick=toggleMacroRecording;
    reportActivity();
  });
  const style=document.createElement('style');style.textContent=`
    .software-update-dot{color:var(--accent)}
    #appUpdatesCard [hidden],#firmwareUpdatesCard [hidden]{display:none}
    #softwareUpdateNotice{position:fixed;right:24px;top:78px;z-index:10000;max-width:min(440px,calc(100vw - 48px));max-height:calc(100vh - 102px);overflow:auto;box-shadow:0 8px 32px #0009}
    #softwareReleaseNotes{width:min(860px,calc(100vw - 32px));max-height:calc(100vh - 32px);padding:0;overflow:hidden;color:var(--text);box-shadow:0 8px 32px #0009}
    #softwareReleaseNotes[open]{display:flex;flex-direction:column}
    #softwareReleaseNotes::backdrop{background:var(--app-release-overlay)}
    #softwareReleaseNotes header{display:flex;align-items:center;justify-content:space-between;gap:16px;flex:none;padding:14px 20px;border-bottom:1px solid var(--line)}
    #softwareReleaseNotes h3{color:var(--accent2);margin:0}
    #softwareReleaseNotes .fn-modal-close{flex:none}
    #softwareReleaseNotes .release-notes-list{min-height:0;overflow:auto;overscroll-behavior:contain;padding:0 20px 16px;scrollbar-width:thin;scrollbar-color:var(--app-control-line) transparent}
    #softwareReleaseNotes h4{margin:12px 0 6px;font-size:13px;color:var(--muted)}
    #softwareReleaseNotes table{width:100%;border-collapse:collapse;font-size:14px;line-height:1.4}
    #softwareReleaseNotes th,#softwareReleaseNotes td{border-top:1px solid var(--line);padding:10px 0;text-align:left;vertical-align:top}
    #softwareReleaseNotes th{width:min(30%,180px);padding-right:16px}
    #softwareReleaseNotes td{color:var(--muted)}
  `;document.head.appendChild(style);
  paint();
})();
