import { mountWorkspace } from './shared/workspace.js';
try {
  const { Adapter }=globalThis.chrome?.webview?await import('./desktop/adapter.js'):await import('./extension/adapter.js');
  await mountWorkspace(new Adapter());
}catch(error){
  const message=document.createElement('p');message.setAttribute('role','alert');message.textContent='Leaf could not start: '+error.message;const app=document.getElementById('app');app.replaceChildren(message);
  const retry=document.createElement('button');retry.textContent='Retry';retry.onclick=()=>location.reload();app.append(retry);
  if(globalThis.chrome?.runtime?.id&&localStorage.getItem('leaf-library-mode')==='shared'){const local=document.createElement('button');local.textContent='Open local browser library';local.onclick=()=>{localStorage.setItem('leaf-library-mode','local');location.href='index.html';};app.append(local);}
}
