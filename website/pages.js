/* Moves between pages without a full reload, so the music never stops or restarts.
   If anything fails, the link simply loads the normal way. */
(function(){
  if(!/^https?:$/.test(location.protocol)||!window.fetch||!history.pushState)return;
  var PAGES=/\/(index\.html|features\.html|download\.html|credits\.html|privacy\.html)?$/,current=location.pathname,turn=0;
  function show(url,push){
    var mine=++turn;
    fetch(url).then(function(r){if(!r.ok)throw 0;return r.text();}).then(function(html){
      if(mine!==turn)return;
      var doc=new DOMParser().parseFromString(html,'text/html');
      doc.body.querySelectorAll('script').forEach(function(s){s.remove();});
      if(push)history.pushState(null,'',url);
      current=location.pathname;
      document.title=doc.title;
      document.body.className=doc.body.className;
      document.body.innerHTML=doc.body.innerHTML;
      scrollTo({top:0,behavior:'instant'});
      window.moveitPage();
    }).catch(function(){location.href=url;});
  }
  document.addEventListener('click',function(e){
    var a=e.target.closest&&e.target.closest('a');
    if(!a||e.defaultPrevented||e.button!==0||e.ctrlKey||e.metaKey||e.shiftKey||e.altKey||a.target||a.hasAttribute('download'))return;
    if(a.origin!==location.origin||a.hash||!PAGES.test(a.pathname))return;
    e.preventDefault();show(a.href,true);
  });
  addEventListener('popstate',function(){if(location.pathname!==current)show(location.href,false);});
})();
