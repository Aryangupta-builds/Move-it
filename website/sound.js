/* Soft background music and click sounds, generated in the browser with Web Audio (no audio files).
   Browsers allow sound only after a tap, click or key press, so it starts on the first one. */
(function(){
  var AC=window.AudioContext||window.webkitAudioContext,nav=document.querySelector('.nav');
  if(!AC||!nav)return;
  var MUSIC=0.5,CLICK=0.07;   // loudness: change these two numbers to taste
  var credits=!!document.querySelector('.crawl');
  var ctx,master,bus,next=0,step=0,on=true;
  try{on=localStorage.getItem('mi-sound')!=='off';}catch(e){}
  var CHORDS=[[48,55,59,62,64],[45,52,55,59,60],[41,48,52,55,57],[43,50,55,57,60]];  // Cmaj9, Am9, Fmaj9, Gsus
  var LEN=8;
  function hz(m){return 440*Math.pow(2,(m-69)/12);}

  var btn=document.createElement('button');
  btn.type='button';btn.className='snd';
  nav.insertBefore(btn,nav.querySelector('.burger'));
  if(getComputedStyle(nav.querySelector('.burger')).display==='none')nav.appendChild(btn);
  function paint(){
    var playing=on&&ctx&&ctx.state==='running';
    btn.setAttribute('aria-pressed',!!playing);
    btn.setAttribute('aria-label',playing?'Turn sound off':'Turn sound on');
    btn.innerHTML='<svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M4 9v6h4l5 4V5L8 9H4z"/>'+(playing?'<path d="M16.5 8.5a5 5 0 0 1 0 7M19 6a8.5 8.5 0 0 1 0 12"/>':'<path d="M17 9l5 6M22 9l-5 6"/>')+'</svg>';
  }

  function build(){
    ctx=new AC();
    master=ctx.createGain();master.connect(ctx.destination);
    bus=ctx.createGain();bus.gain.value=MUSIC;
    var soft=ctx.createBiquadFilter();soft.type='lowpass';soft.frequency.value=2200;
    bus.connect(soft);soft.connect(master);
    // reverb: a short decaying noise tail
    var n=Math.floor(ctx.sampleRate*2.8),ir=ctx.createBuffer(2,n,ctx.sampleRate);
    for(var c=0;c<2;c++){var d=ir.getChannelData(c);for(var i=0;i<n;i++)d[i]=(Math.random()*2-1)*Math.pow(1-i/n,3);}
    var rv=ctx.createConvolver(),wet=ctx.createGain();rv.buffer=ir;wet.gain.value=0.6;
    soft.connect(rv);rv.connect(wet);wet.connect(master);
    ctx.onstatechange=paint;
    setInterval(schedule,400);
  }
  function tone(freq,at,attack,hold,release,vol,type,out){
    var o=ctx.createOscillator(),g=ctx.createGain();
    o.type=type;o.frequency.value=freq;
    g.gain.setValueAtTime(0,at);
    g.gain.linearRampToValueAtTime(vol,at+attack);
    g.gain.setValueAtTime(vol,at+attack+hold);
    g.gain.exponentialRampToValueAtTime(0.0001,at+attack+hold+release);
    o.connect(g);g.connect(out);o.start(at);o.stop(at+attack+hold+release+0.05);
  }
  function schedule(){
    if(!on||ctx.state!=='running')return;
    if(next<ctx.currentTime)next=ctx.currentTime+0.1;
    while(next<ctx.currentTime+1.5){
      var ch=CHORDS[step%CHORDS.length];
      ch.forEach(function(m,i){
        var v=i?0.028:0.05;
        tone(hz(m)*1.002,next,2.4,LEN-2.4,3,v,'sine',bus);
        tone(hz(m)*0.998,next,3,LEN-3,3,v*0.35,'triangle',bus);
      });
      // quiet piano-like notes; a little busier while the credits roll
      var beats=credits?[0,1,2,3,4,5,6,7]:[1,3.5,6],order=[1,2,4,3,2,4,3,1];
      beats.forEach(function(b,i){
        var f=hz(ch[order[i%order.length]]+12),t=next+b*(LEN/8);
        tone(f,t,0.01,0,2.2,0.05,'sine',bus);tone(f*2,t,0.01,0,0.9,0.01,'sine',bus);
      });
      next+=LEN;step++;
    }
  }
  function start(){
    if(!ctx)build();
    master.gain.cancelScheduledValues(ctx.currentTime);
    master.gain.setValueAtTime(0.0001,ctx.currentTime);
    master.gain.exponentialRampToValueAtTime(1,ctx.currentTime+1.5);
    ctx.resume().then(function(){schedule();paint();});
  }
  function stop(){if(ctx)ctx.suspend().then(paint);paint();}
  function tick(){
    if(!on||!ctx||ctx.state!=='running')return;
    var t=ctx.currentTime;
    tone(1320,t,0.004,0,0.07,CLICK,'sine',master);tone(1980,t+0.018,0.004,0,0.06,CLICK*0.5,'sine',master);
  }

  btn.addEventListener('click',function(){
    var playing=on&&ctx&&ctx.state==='running';
    on=!playing;
    try{localStorage.setItem('mi-sound',on?'on':'off');}catch(e){}
    if(on)start();else stop();
  });
  function unlock(e){if(on&&!btn.contains(e.target)&&(!ctx||ctx.state!=='running'))start();}
  ['click','touchend','keydown'].forEach(function(t){document.addEventListener(t,unlock,true);});

  document.addEventListener('click',function(e){
    var el=e.target.closest&&e.target.closest('a,button,summary');
    if(!el||el===btn)return;
    tick();
    // hold page changes for a moment so the click can be heard
    if(el.tagName==='A'&&on&&ctx&&!e.defaultPrevented&&e.button===0&&!(e.ctrlKey||e.metaKey||e.shiftKey||e.altKey)&&!el.target&&!el.hasAttribute('download')&&el.origin===location.origin&&/\.html$/.test(el.pathname)){
      e.preventDefault();setTimeout(function(){location.href=el.href;},120);
    }
  });
  document.addEventListener('visibilitychange',function(){
    if(!ctx||!on)return;
    if(document.hidden)ctx.suspend();else ctx.resume().then(paint);
  });
  paint();
  if(on){try{if(navigator.userActivation&&navigator.userActivation.hasBeenActive)start();}catch(e){}}
})();
