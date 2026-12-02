import { PDFDocument, StandardFonts, rgb } from 'pdf-lib';
import { mkdir, writeFile } from 'node:fs/promises';
import { join } from 'node:path';

// Original, deliberately short reading material for the clearly labelled preview.
const samples = [
  ['attention','On paying attention','Notes on an ordinary day',[
    ['THE THINGS WE NOTICE','A familiar street changes when we stop trying to get somewhere.','There is a patch of afternoon sun on the wall. A window left open.','A small tree growing in a space that did not seem large enough.','','Attention does not have to be an ambitious practice. Sometimes','it begins with looking up, and leaving the phone in your pocket.'],
    ['A SMALL EXPERIMENT','Take ten minutes with one ordinary thing. A cup. A doorway.','The view from your desk. Write down what you notice, then stay.','','The second list is often more interesting than the first.','There is always something that arrives a little later.'],
  ]],
  ['margins','A life in the margins','A small collection of thoughts',[
    ['A CONVERSATION WITH THE PAGE','A margin is a little room beside someone else\'s thought.','You can agree, ask a question, or follow a different direction.','There is no need to make your handwriting particularly neat.','','The useful note is the one that helps you find your way back.','A word, a line, a question mark. Enough to begin again.'],
    ['RETURNING TO A BOOK','The second reading belongs to a different reader.','You have brought new questions to a page that stayed the same.','','Let your old notes speak, but leave room for another answer.','A book with margins can hold more than one version of you.'],
  ]],
  ['walking','The shape of a walk','Field notes, no. 01',[
    ['WITHOUT A DESTINATION','A walk does not need to produce anything.','It can be a loop around the block, or the long way home.','The distance matters less than the change in pace.','','Look for a route with a small surprise: a quiet lane, a bench,','a line of trees you have only ever seen from the other side.'],
    ['FIELD NOTES','Record a sound. Describe a color without naming it.','Notice where the air changes, and where you slow down.','','A map tells you how to return to a place.','A note reminds you why you might want to.'],
  ]],
  ['systems','Small systems, better days','A working notebook',[
    ['MAKE THE NEXT STEP VISIBLE','A useful system makes one decision easier.','Keep the current book near the chair. Put the notebook where','the question occurs. Leave a clear place for unfinished work.','','Start with the moment that keeps interrupting you.','Make a small change, and see what happens over a week.'],
    ['LEAVE ROOM TO CHANGE','A system should earn the attention it asks from you.','If maintaining the list takes longer than doing the work,','the list may be asking for too much.','','Keep what reduces friction. Remove what merely looks orderly.','The point is to make room for the things you want to do.'],
  ]],
  ['light','An afternoon of light','Observations from a window',[
    ['A MOVING PICTURE','The room is the same, but the edges keep changing.','Light crosses the floor, reaches the table, and disappears.','For a few minutes, an ordinary object becomes unfamiliar.','','A photograph can hold the shape of that moment.','A note can hold what made you stop to look.'],
    ['LOOK AGAIN TOMORROW','Try the same view at a different hour.','Watch the shadows before deciding where the light comes from.','','There is no perfect afternoon to wait for.','The window is already showing you something.'],
  ]],
  ['space','Making room','On keeping what matters',[
    ['WHAT NEEDS TO BE CLOSE','A room is shaped by what we return to.','A chair by the window. A shelf of books. A table that leaves','enough space to open a notebook beside a cup of tea.','','Before adding something, notice what is already useful.','Before removing it, remember why you kept it.'],
    ['A LITTLE LESS IN THE WAY','Clarity is not the absence of things.','It is knowing where the things you need can be found.','','Give the everyday objects an easy place to return to.','Leave the rest of the room for living.'],
  ]],
];
export async function buildPreviewSamples(dist) {
  await mkdir(join(dist,'samples'),{recursive:true});
  for(const [id,title,subtitle,sections] of samples) {
    const pdf=await PDFDocument.create();pdf.setTitle(title);pdf.setAuthor('Leaf · Original preview sample');
    const serif=await pdf.embedFont(StandardFonts.TimesRoman),sans=await pdf.embedFont(StandardFonts.Helvetica),italic=await pdf.embedFont(StandardFonts.TimesRomanItalic);
    sections.forEach(([heading,...lines],index)=>{
      const page=pdf.addPage([595,842]),ink=rgb(.19,.17,.15),muted=rgb(.48,.44,.39),line=rgb(.85,.82,.77);
      page.drawText('LEAF / READING ROOM / ORIGINAL SAMPLE',{x:62,y:784,size:8,font:sans,color:muted});
      page.drawLine({start:{x:62,y:766},end:{x:533,y:766},color:line,thickness:.6});
      const words=title.split(' '),titleLines=[''];
      for(const word of words){const last=titleLines.length-1,next=(titleLines[last]+' '+word).trim();if(serif.widthOfTextAtSize(next,38)>455)titleLines.push(word);else titleLines[last]=next;}
      titleLines.forEach((text,i)=>page.drawText(text,{x:62,y:696-i*45,size:38,font:serif,color:ink}));
      page.drawText(subtitle,{x:64,y:590,size:13,font:italic,color:muted});
      page.drawText(heading,{x:64,y:522,size:8,font:sans,color:muted});
      lines.forEach((text,i)=>{if(text)page.drawText(text,{x:64,y:485-i*25,size:14,font:serif,color:ink});});
      page.drawLine({start:{x:62,y:62},end:{x:533,y:62},color:line,thickness:.6});
      page.drawText('An original sample for the Leaf interface preview.',{x:64,y:43,size:9,font:italic,color:muted});page.drawText(String(index+1).padStart(2,'0'),{x:518,y:43,size:9,font:sans,color:muted});
    });
    await writeFile(join(dist,'samples',id+'.pdf'),await pdf.save());
  }
}
