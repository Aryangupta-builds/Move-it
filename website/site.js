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
  // Downloads. Android and Windows: the signed files of the newest GitHub release (nothing is committed to the repo any more).
  // Windows: the installer of the newest GitHub release, as soon as one exists.
  var REL='https://github.com/'+REPO+'/releases';
  var APK=REL+'/latest/download/MoveIt-Companion.apk';
  // Google Play listing of the Android app. Leave EMPTY until the app is live on Play: the button then stays hidden and nothing points to a dead page.
  // When it is live, put the full https://play.google.com/store/apps/details?id=com.moveit.companion address here (and nowhere else).
  var PLAY_URL='';
  if(PLAY_URL){
    document.querySelectorAll('[data-play]').forEach(function(a){a.href=PLAY_URL;a.style.display='';});
    document.querySelectorAll('[data-noplay]').forEach(function(e){e.style.display='none';});
    document.querySelectorAll('[data-hasplay]').forEach(function(e){e.style.display='';});
  }
  // Android tablets often ask for the desktop site and then call themselves "Linux" (not "Android"),
  // so any touch screen that is not Windows, Apple or ChromeOS counts as Android too.
  var ua=navigator.userAgent,uad=navigator.userAgentData;
  var touch=navigator.maxTouchPoints>0||'ontouchstart' in window||matchMedia('(any-pointer:coarse)').matches;
  var android=/Android/i.test(ua)||!!(uad&&uad.platform==='Android')||(touch&&!/Windows|Macintosh|iPhone|iPad|CrOS/.test(ua));
  // open the site with ?device at the end of the address to see what the browser reports
  if(/[?&]device\b/.test(location.search)&&!document.getElementById('devinfo')){
    var info=document.createElement('pre');info.id='devinfo';
    info.textContent='site v4\nandroid: '+android+'\ntouch: '+touch+' ('+navigator.maxTouchPoints+')\nplatform: '+navigator.platform+' / '+(uad?uad.platform:'-')+'\n'+ua;
    info.style.cssText='position:fixed;left:8px;right:8px;bottom:8px;z-index:99;padding:12px;background:#000;color:#fff;font:13px/1.5 monospace;white-space:pre-wrap';
    document.body.appendChild(info);
  }
  function each(q,f){document.querySelectorAll(q).forEach(f);}
  if(android){
    each('.st-hero .btn.p,.nav .dl',function(a){a.textContent='Download for Android';a.href=APK;a.removeAttribute('data-win');});
    var box=document.querySelector('#release .btns'),ab=box&&box.querySelector('[data-apk]');
    if(ab){box.insertBefore(ab,box.firstChild);each('#release .btn',function(a){a.classList.toggle('p',a===ab);});}
  }
  function noWindows(){
    each('[data-ver]',function(e){e.textContent='not released yet';});
    if(android)each('.st-hero .btn.p,.nav .dl,[data-apk]',function(a){a.href=REL;});   // no release yet: the releases page, not a dead link
    each('#release [data-win]',function(a){a.textContent='Windows app coming soon';});   // home page button stays "Download for Windows"
  }
  if(document.querySelector('[data-win],[data-ver]')){
    fetch('https://api.github.com/repos/'+REPO+'/releases/latest').then(function(r){if(r.status===404)return null;if(!r.ok)throw 0;return r.json();}).then(function(j){
      if(!j)return noWindows();
      var exe=(j.assets||[]).filter(function(a){return /\.(exe|msi)$/i.test(a.name);});
      var win=exe.filter(function(a){return a.name==='MoveIt-Setup.exe';})[0]||exe[0];
      if(!win)return noWindows();
      each('[data-ver]',function(e){e.textContent=j.tag_name;});
      var apk=(j.assets||[]).filter(function(a){return a.name==='MoveIt-Companion.apk';})[0];
      if(apk)each('[data-apk]'+(android?',.st-hero .btn.p,.nav .dl':''),function(a){a.href=apk.browser_download_url;});
      each('[data-win]',function(a){a.textContent='Download for Windows';a.href=win.browser_download_url;});
    }).catch(function(){each('[data-ver]',function(e){e.textContent='see GitHub releases';});});
  }
};
window.moveitPage();
