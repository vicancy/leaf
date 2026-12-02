import { WEB_ORIGINS, FILE_ORIGINS } from '../auto-open.js';

export async function showBrowserSettings(){
  const api=globalThis.chrome;if(!api?.runtime?.id)throw new Error('Automatic opening is available when Leaf is loaded as an extension.');
  document.getElementById('host-settings-panel')?.remove();
  const panel=document.createElement('dialog');panel.id='host-settings-panel';panel.setAttribute('aria-label','PDF opening settings');
  panel.innerHTML='<h2>Open PDFs in Leaf</h2><div class="shelf-checkboxes"><label><input id="auto-web" type="checkbox">Website PDFs</label><label><input id="auto-local" type="checkbox">Local PDF links</label></div><p id="file-access-hint" hidden>Enable “Allow access to file URLs” in extension details to open local links.</p><p id="auto-error" class="form-error" role="alert" hidden></p><div class="dialog-actions"><button id="extension-details" class="quiet-button">Extension details</button><button id="auto-done" class="primary-button">Done</button></div>';
  document.body.append(panel);panel.showModal();
  const shared=document.createElement('button');shared.className='quiet-button';shared.textContent='Connect to desktop library';panel.querySelector('.dialog-actions').prepend(shared);
  shared.onclick=async()=>{try{if(!await api.permissions.request({permissions:['nativeMessaging']}))throw new Error('Desktop library access was not granted.');localStorage.setItem('leaf-library-mode','shared');location.href='index.html';}catch(error){panel.querySelector('#auto-error').hidden=false;panel.querySelector('#auto-error').textContent=error.message;}};
  const $=id=>panel.querySelector('#'+id);
  const send=async message=>{const result=await api.runtime.sendMessage(message);if(!result?.ok)throw new Error(result?.error||'The extension did not respond.');return result.value;};
  const show=value=>{$('auto-web').checked=value.autoOpenWeb&&value.webGranted;$('auto-local').checked=value.autoOpenLocal&&value.fileGranted;$('file-access-hint').hidden=value.fileAccess;};
  $('auto-done').onclick=()=>panel.close();panel.onclose=()=>panel.remove();
  $('extension-details').onclick=()=>send({type:'extension-details'}).catch(error=>{$('auto-error').hidden=false;$('auto-error').textContent=error.message;});
  show(await send({type:'auto-status'}));
  for(const [id,origins]of [['auto-web',WEB_ORIGINS],['auto-local',FILE_ORIGINS]])$(id).onchange=async()=>{
    const enabled=$(id).checked,patch={autoOpenWeb:$('auto-web').checked,autoOpenLocal:$('auto-local').checked};
    $('auto-error').hidden=true;$('auto-web').disabled=$('auto-local').disabled=true;
    try{if(enabled&&!await api.permissions.request({origins}))throw new Error('Access was not granted.');show(await send({type:'auto-configure',...patch}));if(!enabled)await api.permissions.remove({origins});}
    catch(error){$('auto-error').hidden=false;$('auto-error').textContent=error.message;show(await send({type:'auto-status'}));}
    finally{$('auto-web').disabled=$('auto-local').disabled=false;}
  };
}
