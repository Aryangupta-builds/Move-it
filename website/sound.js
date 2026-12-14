/* Soft background music and click sounds, generated in the browser with Web Audio (no audio files).
   Browsers allow sound only after a tap, click or key press, so it starts on the first one. */
(function(){
  var AC=window.AudioContext||window.webkitAudioContext;
  if(!AC)return;
  var MUSIC=0.5,CLICK=0.07;   // loudness: change these two numbers to taste
  var ctx,master,bus,next=0,step=0;
  var CHORDS=[[48,55,59,62,64],[45,52,55,59,60],[41,48,52,55,57],[43,50,55,57,60]];  // Cmaj9, Am9, Fmaj9, Gsus
  var LEN=8;
  function hz(m){return 440*Math.pow(2,(m-69)/12);}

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
    if(ctx.state!=='running')return;
    if(next<ctx.currentTime)next=ctx.currentTime+0.1;
    while(next<ctx.currentTime+1.5){
      var ch=CHORDS[step%CHORDS.length];
      ch.forEach(function(m,i){
        var v=i?0.028:0.05;
        tone(hz(m)*1.002,next,2.4,LEN-2.4,3,v,'sine',bus);
        tone(hz(m)*0.998,next,3,LEN-3,3,v*0.35,'triangle',bus);
      });
      // quiet piano-like notes, the same on every page
      var beats=[1,3.5,6],order=[1,2,4,3,2,4,3,1];
      beats.forEach(function(b,i){
        var f=hz(ch[order[i%order.length]]+12),t=next+b*(LEN/8);
        tone(f,t,0.01,0,2.2,0.05,'sine',bus);tone(f*2,t,0.01,0,0.9,0.01,'sine',bus);
      });
      next+=LEN;step++;
    }
  }
  function start(){
    if(!ctx){
      build();
      master.gain.setValueAtTime(0.0001,ctx.currentTime);
      master.gain.exponentialRampToValueAtTime(1,ctx.currentTime+1.5);
    }
    ctx.resume().then(schedule);
  }
  // click sounds: each kind of button has its own, played over the music
  function note(f,delay,len,vol,type){tone(f,ctx.currentTime+delay,0.004,0,len,vol||CLICK,type||'sine',master);}
  function swish(from,to){
    var t=ctx.currentTime,n=Math.floor(ctx.sampleRate*0.22),buf=ctx.createBuffer(1,n,ctx.sampleRate),d=buf.getChannelData(0);
    for(var i=0;i<n;i++)d[i]=(Math.random()*2-1)*Math.sin(Math.PI*i/n);
    var src=ctx.createBufferSource(),f=ctx.createBiquadFilter(),g=ctx.createGain();
    src.buffer=buf;f.type='bandpass';f.Q.value=1.4;g.gain.value=CLICK*2;
    f.frequency.setValueAtTime(from,t);f.frequency.exponentialRampToValueAtTime(to,t+0.2);
    src.connect(f);f.connect(g);g.connect(master);src.start(t);
  }
  var menuOpen=false;
  function sfx(el){
    if(!ctx)return;
    var href=el.getAttribute('href')||'',text=el.textContent.trim();
    if(el.classList.contains('burger')){menuOpen=el.getAttribute('aria-expanded')!=='true';return menuOpen?swish(500,3200):swish(3200,500);}
    if(/\.(apk|exe|msi)$/i.test(href)){[523,659,784,1047].forEach(function(f,i){note(f,i*0.07,0.35);});return;}   // download: rising chime
    if(/coming soon/i.test(text)){note(392,0,0.18);note(311,0.1,0.28);return;}                                       // not available yet
    if(el.classList.contains('brand')){note(784,0,0.5);note(1175,0.05,0.6,CLICK*0.6);return;}                        // logo: bell
    if(/features\.html/.test(href)){note(587,0,0.1,CLICK,'triangle');note(880,0.06,0.16,CLICK,'triangle');return;}
    if(/privacy\.html|terms\.html/.test(href)){note(440,0,0.14,CLICK,'triangle');return;}
    if(/credits\.html/.test(href)){[659,831,988].forEach(function(f){note(f,0,0.45,CLICK*0.6);});return;}             // credits: chord
    if(/download\.html/.test(href)){note(698,0,0.1);note(1047,0.07,0.22);return;}
    if(/github\.com/.test(href)){note(1568,0,0.05);note(1568,0.08,0.05);return;}                                     // outside link: double tick
    if(/^mailto:/.test(href)){note(988,0,0.12);note(740,0.08,0.2);return;}
    note(1320,0,0.07);note(1980,0.018,0.06,CLICK*0.5);
  }
  function unlock(){if(!ctx||ctx.state!=='running')start();}
  ['click','touchend','keydown'].forEach(function(t){document.addEventListener(t,unlock,true);});
  document.addEventListener('click',function(e){
    var el=e.target.closest&&e.target.closest('a,button,summary');
    if(el)sfx(el);
  },true);
  document.addEventListener('visibilitychange',function(){
    if(!ctx)return;
    if(document.hidden)ctx.suspend();else ctx.resume();
  });
  if(navigator.userActivation&&navigator.userActivation.hasBeenActive)start();
})();
