(function(){
  var REPO='Aryangupta-builds/Move-it',reduce=matchMedia('(prefers-reduced-motion:reduce)').matches;
  var nav=document.querySelector('.nav'),bg=document.querySelector('.burger');
  if(bg)bg.addEventListener('click',function(){var o=nav.classList.toggle('open');bg.setAttribute('aria-expanded',o);});
  // Android visitors get the app for their phone, not the Windows installer
  var hd=document.querySelector('.st-hero .btn.p');
  if(hd&&/Android/i.test(navigator.userAgent)){hd.textContent='Download for Android';hd.href='https://github.com/'+REPO+'/raw/main/Companion/MoveIt-Companion.apk';hd.removeAttribute('data-dl');}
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

  var cr=document.querySelector('.crawl');
  if(cr&&!reduce){var go=true,y=0;['wheel','touchstart','keydown','mousedown'].forEach(function(e){cr.addEventListener(e,function(){go=false;},{passive:true});});
    setTimeout(function(){y=cr.scrollTop;(function s(){if(!go)return;y+=.7;cr.scrollTop=y;if(cr.scrollTop+cr.clientHeight<cr.scrollHeight-1)requestAnimationFrame(s);})();},1200);}
  var shots=window.MOVEIT_SHOTS||[],sec=document.getElementById('shots');
  if(sec&&shots.length){var box=sec.querySelector('.shots');
    shots.forEach(function(s){var f=document.createElement('figure'),i=new Image();i.src=s.src;i.alt=s.alt||'';i.loading='lazy';f.appendChild(i);
      if(s.caption){var c=document.createElement('figcaption');c.textContent=s.caption;f.appendChild(c);}box.appendChild(f);});
    sec.hidden=false;}
  var rel=document.getElementById('release');
  if(rel||document.querySelector('[data-ver]')){
    fetch('https://api.github.com/repos/'+REPO+'/releases/latest').then(function(r){if(!r.ok)throw 0;return r.json();}).then(function(j){
      document.querySelectorAll('[data-ver]').forEach(function(e){e.textContent=j.tag_name;});
      document.querySelectorAll('[data-dl]').forEach(function(a){a.href=j.html_url;});
      if(rel){var ul=rel.querySelector('.assets');(j.assets||[]).forEach(function(a){var li=document.createElement('li'),l=document.createElement('a');
        l.href=a.browser_download_url;var n=document.createElement('span');n.textContent=a.name;var s=document.createElement('span');s.textContent=(a.size/1048576).toFixed(1)+' MB';
        l.appendChild(n);l.appendChild(s);li.appendChild(l);ul.appendChild(li);});}
    }).catch(function(){});}
})();
