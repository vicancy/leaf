// Capture the production browser handshake without launching a browser or host.
import {NativeBridge} from '../../src/extension/native-bridge.js';
let receive,hello;
const port={onMessage:{addListener:fn=>receive=fn},onDisconnect:{addListener(){}},disconnect(){},postMessage(message){
  hello=message.payload;
  queueMicrotask(()=>receive({id:message.id,ok:true,value:{libraryId:'review-library',schema:8,profile:'NotesWriteback'}}));
}};
const bridge=new NativeBridge({runtime:{connect:()=>port},storage:{getItem:()=>null,setItem(){}}});
await bridge.connect();
process.stdout.write(JSON.stringify(hello));
