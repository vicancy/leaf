import data from './unicode-name-data.js';
let shared=false;
export function useSharedNameKeys(){shared=true;}
export const catalogNameKey=value=>shared?nameKey(value):String(value??'').normalize('NFKC').trim().toLocaleLowerCase();
const white=c=>c>=9&&c<=13||[32,133,160,5760,8232,8233,8239,8287,12288].includes(c)||c>=8192&&c<=8202;
export function nameKey(value){
  const chars=Array.from(String(value??''),x=>x.codePointAt(0));while(white(chars[0]))chars.shift();while(white(chars.at(-1)))chars.pop();
  return String.fromCodePoint(...nfc(nfc(chars).flatMap(c=>data.fold[c]??[c])));
}
function nfc(input){
  const chars=[],cls=c=>data.classes[c]??0;
  function expand(c){const s=c-0xac00;if(s>=0&&s<11172){chars.push(0x1100+Math.floor(s/588),0x1161+Math.floor(s%588/28));if(s%28)chars.push(0x11a7+s%28);}else if(data.decompose[c])data.decompose[c].forEach(expand);else chars.push(c);}
  input.forEach(expand);
  for(let i=1;i<chars.length;i++){const current=cls(chars[i]);if(!current)continue;let j=i;while(j>0&&cls(chars[j-1])>current){[chars[j],chars[j-1]]=[chars[j-1],chars[j]];j--;}}
  if(!chars.length)return chars;const result=[chars[0]];let starter=0,last=cls(chars[0]);
  for(const c of chars.slice(1)){const current=cls(c),first=result[starter];let composed=data.compose[first+','+c];
    if(first>=0x1100&&first<0x1113&&c>=0x1161&&c<0x1176)composed=0xac00+((first-0x1100)*21+c-0x1161)*28;
    else if(first>=0xac00&&first<0xd7a4&&(first-0xac00)%28===0&&c>0x11a7&&c<0x11c3)composed=first+c-0x11a7;
    if(composed&&(last===0||last<current))result[starter]=composed;else{if(!current)starter=result.length;result.push(c);last=current;}
  }return result;
}
