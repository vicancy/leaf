export function initializeReaderToolbar({state,save}) {
  const toolbar=document.getElementById('annotation-toolbar'),toggle=document.getElementById('toggle-annotation-toolbar');
  const header=document.getElementById('reader-toolbar'),body=document.querySelector('.reader-body'),menu=document.getElementById('toolbar-layout-options');
  const compact=document.createElement('div');compact.id='compact-reader-tools';compact.className='compact-reader-tools';compact.setAttribute('popover','auto');compact.setAttribute('aria-label','Annotation tools');document.getElementById('reading-shell').append(compact);
  function updateToggle(){
    const expanded=state.toolbarLayout==='compact'?compact.matches(':popover-open'):state.toolbarVisible;
    toggle.setAttribute('aria-pressed',expanded);toggle.setAttribute('aria-expanded',expanded);
    toggle.title=(expanded?'Hide':'Show')+' annotation toolbar';toggle.setAttribute('aria-label',toggle.title);
  }
  function position(){
    const anchor=toggle.getBoundingClientRect();compact.style.left=Math.max(8,Math.min(innerWidth-348,anchor.right-340))+'px';compact.style.top=anchor.bottom+8+'px';
  }
  function apply(){
    if(compact.matches(':popover-open'))compact.hidePopover();
    toolbar.dataset.layout=state.toolbarLayout;
    toolbar.hidden=state.toolbarLayout!=='compact'&&!state.toolbarVisible;
    if(state.toolbarLayout==='vertical')body.prepend(toolbar);
    else if(state.toolbarLayout==='compact')compact.append(toolbar);
    else header.append(toolbar);
    for(const option of menu.querySelectorAll('[data-toolbar-layout]'))option.setAttribute('aria-checked',option.dataset.toolbarLayout===state.toolbarLayout);
    updateToggle();
  }
  toggle.onclick=()=>{
    if(state.toolbarLayout==='compact'){if(compact.matches(':popover-open'))compact.hidePopover();else compact.showPopover();}
    else{state.toolbarVisible=!state.toolbarVisible;apply();save();}
  };
  menu.addEventListener('click',event=>{
    const option=event.target.closest('[data-toolbar-layout]');if(!option)return;
    state.toolbarLayout=option.dataset.toolbarLayout;state.toolbarVisible=true;menu.open=false;apply();save();
    if(state.toolbarLayout==='compact')compact.showPopover();else toggle.focus({preventScroll:true});
  });
  compact.addEventListener('beforetoggle',event=>{if(event.newState==='open')position();});
  compact.addEventListener('toggle',updateToggle);
  menu.addEventListener('toggle',()=>{if(menu.open)document.getElementById('reading-options').open=false;});
  document.addEventListener('pointerdown',event=>{if(!menu.contains(event.target))menu.open=false;});
  menu.addEventListener('keydown',event=>{if(event.key==='Escape'){event.preventDefault();event.stopPropagation();menu.open=false;menu.querySelector('summary').focus();}});
  window.addEventListener('resize',()=>{if(compact.matches(':popover-open'))position();});
  apply();
  return {toolSelected(){if(compact.matches(':popover-open'))compact.hidePopover();}};
}
