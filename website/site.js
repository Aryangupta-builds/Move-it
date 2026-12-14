window.moveitPage=function(){
  var REPO='Aryangupta-builds/Move-it',reduce=matchMedia('(prefers-reduced-motion:reduce)').matches;
  var nav=document.querySelector('.nav'),bg=document.querySelector('.burger');
  if(bg)bg.addEventListener('click',function(){var o=nav.classList.toggle('open');bg.setAttribute('aria-expanded',o);});
  // opening sequence on the landing page: logo first, then the scene builds
  var st=document.getElementById('stage');
  if(st){
    var seen=false;try{seen=sessionStorage.getItem('mi-seq');}catch(e){}
    var timers=[];
    function finish(){timers.forEach(clearTimeout);st.classList.add('open','moved','scene-in','hero-in');document.body.classList.add('nav-in');try{sessionStorage.setItem('mi-seq','1');}catch(e){}}
    if(reduce||seen){st.classList.add('skip');finish();}
    else{
      var at=function(ms,f){timers.push(setTimeout(f,ms));};
      at(400,function(){st.classList.add('open');});
      at(1900,function(){st.classList.add('moved');});
      at(2300,function(){document.body.classList.add('nav-in');});
      at(2800,function(){st.classList.add('scene-in');});
      at(3500,function(){st.classList.add('hero-in');try{sessionStorage.setItem('mi-seq','1');}catch(e){}});
      ['click','keydown','touchstart'].forEach(function(e){addEventListener(e,function(){finish();},{once:true,passive:true});});
    }
  }

  // credits keep rolling; wheel, touch and keys move them too, and the roll carries on from there
  var cr=document.querySelector('.crawl');
  if(cr&&!reduce){
    var pos=0,set=0,last=0,idle=0,held=false,SPEED=40;   // SPEED = pixels per second
    cr.addEventListener('touchstart',function(){held=true;},{passive:true});
    ['touchend','touchcancel'].forEach(function(e){cr.addEventListener(e,function(){held=false;idle=performance.now()+300;},{passive:true});});
    cr.addEventListener('mousedown',function(e){if(e.button===1)e.preventDefault();});   // wheel press would start the browser's own autoscroll
    var roll=function(now){
      if(!cr.isConnected)return;   // left the credits page
      var dt=last?Math.min(now-last,100)/1000:0;last=now;
      if(Math.abs(cr.scrollTop-set)>1.5){pos=set=cr.scrollTop;idle=now+150;}   // the visitor scrolled
      else if(!held&&now>idle){pos=Math.min(pos+SPEED*dt,cr.scrollHeight-cr.clientHeight);cr.scrollTop=pos;set=cr.scrollTop;}
      requestAnimationFrame(roll);
    };
    setTimeout(function(){pos=set=cr.scrollTop;requestAnimationFrame(roll);},1200);
  }
  var shots=window.MOVEIT_SHOTS||[],sec=document.getElementById('shots');
  if(sec&&shots.length){var box=sec.querySelector('.shots');
    shots.forEach(function(s){var f=document.createElement('figure'),i=new Image();i.src=s.src;i.alt=s.alt||'';i.loading='lazy';f.appendChild(i);
      if(s.caption){var c=document.createElement('figcaption');c.textContent=s.caption;f.appendChild(c);}box.appendChild(f);});
    sec.hidden=false;}
  // Downloads. Android: always the newest APK the build workflow commits to the repo.
  // Windows: the installer of the newest GitHub release, as soon as one exists.
  var APK='https://github.com/'+REPO+'/raw/main/Companion/MoveIt-Companion.apk';
  // Android tablets often ask for the desktop site and call themselves "Linux", so a Linux touch screen counts as Android too.
  var ua=navigator.userAgent,android=/Android/i.test(ua)||(/Linux/i.test(ua)&&!/CrOS/.test(ua)&&navigator.maxTouchPoints>1);
  function each(q,f){document.querySelectorAll(q).forEach(f);}
  if(android){
    each('.st-hero .btn.p,.nav .dl',function(a){a.textContent='Download for Android';a.href=APK;a.removeAttribute('data-win');});
    var box=document.querySelector('#release .btns'),ab=box&&box.querySelector('[data-apk]');
    if(ab){box.insertBefore(ab,box.firstChild);each('#release .btn',function(a){a.classList.toggle('p',a===ab);});}
  }
  function noWindows(){
    each('[data-ver]',function(e){e.textContent='not released yet';});
    each('#release [data-win]',function(a){a.textContent='Windows app coming soon';});   // home page button stays "Download for Windows"
  }
  if(document.querySelector('[data-win],[data-ver]')){
    fetch('https://api.github.com/repos/'+REPO+'/releases/latest').then(function(r){if(r.status===404)return null;if(!r.ok)throw 0;return r.json();}).then(function(j){
      if(!j)return noWindows();
      var exe=(j.assets||[]).filter(function(a){return /\.(exe|msi)$/i.test(a.name);});
      var win=exe.filter(function(a){return a.name==='MoveIt-Setup.exe';})[0]||exe[0];
      if(!win)return noWindows();
      each('[data-ver]',function(e){e.textContent=j.tag_name;});
      each('[data-win]',function(a){a.textContent='Download for Windows';a.href=win.browser_download_url;});
    }).catch(function(){each('[data-ver]',function(e){e.textContent='see GitHub releases';});});
  }
};
window.moveitPage();
