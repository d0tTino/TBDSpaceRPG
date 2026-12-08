import { planTransfer, flightState } from './transfer.mjs';

const $ = id => document.getElementById(id);
const au=149597870.7, solarMu=132712440018, day=86400;
const presets={mars:[au,1.523679*au],earth:[1.523679*au,au],jupiter:[au,5.2044*au]};
let plan, frame=null, started=0, from=0;
const format=(n,d=2)=>n.toLocaleString('en-US',{maximumFractionDigits:d,minimumFractionDigits:d});
function loadPreset(){
  const values=presets[$('preset').value];
  if(!values)return;
  $('mu').value=solarMu;$('r1').value=values[0];$('r2').value=values[1];
  $('phase').value=0;$('isp').value=450;$('mass').value=100000;
  calculate();
}
function stop(){
  if(frame!==null)cancelAnimationFrame(frame);
  frame=null;$('play').textContent='Play';
}
function draw(fraction){
  const scale=240/Math.max(plan.r1,plan.r2);
  const map=p=>[p.x*scale,-p.y*scale];
  const place=(id,p)=>{const [x,y]=map(p);$(id).setAttribute('cx',x);$(id).setAttribute('cy',y);};
  const path=(f)=>Array.from({length:121},(_,i)=>{
    const [x,y]=map(flightState(plan,f*i/120).ship);
    return (i?'L':'M')+x.toFixed(3)+' '+y.toFixed(3);
  }).join(' ');
  $('orbit1').setAttribute('r',plan.r1*scale);$('orbit2').setAttribute('r',plan.r2*scale);
  $('travelled').setAttribute('d',path(fraction));
  const state=flightState(plan,fraction);
  place('origin',state.origin);place('destination',state.destination);place('ship',state.ship);
  $('clock').textContent='T + '+format(state.elapsed/day,1)+' DAYS';
  $('percent').textContent=Math.round(fraction*100)+'%';
}
function calculate(){
  stop();
  try{
    const next=planTransfer({mu:$('mu').valueAsNumber,originRadius:$('r1').valueAsNumber,destinationRadius:$('r2').valueAsNumber,phaseDegrees:$('phase').valueAsNumber,isp:$('isp').valueAsNumber,wetMass:$('mass').valueAsNumber});
    plan=next;
    $('error').textContent='';
    $('duration').textContent=format(plan.duration/day,1)+' d';
    $('dv').textContent=format(plan.deltaV)+' km/s';
    $('wait').textContent=format(plan.wait/day,1)+' d';
    $('required').textContent=format(plan.requiredPhase*180/Math.PI,1)+'°';
    $('fuel').textContent=format(plan.propellant/plan.wetMass*100,1)+'%';
    $('synodic').textContent=format(plan.synodicPeriod/day,1)+' d';
    $('burns').textContent='DEPART '+format(plan.departureBurn)+' km/s  |  ARRIVE '+format(plan.arrivalBurn)+' km/s  |  PROPELLANT '+format(plan.propellant,0)+' kg';
    const scale=240/Math.max(plan.r1,plan.r2);
    $('trajectory').setAttribute('d',Array.from({length:121},(_,i)=>{
      const p=flightState(plan,i/120).ship;
      return (i?'L':'M')+(p.x*scale).toFixed(3)+' '+(-p.y*scale).toFixed(3);
    }).join(' '));
    $('progress').value=0;
    $('play').disabled=false;$('progress').disabled=false;
    draw(0);
  }catch(error){
    plan=null;$('error').textContent=error.message;
    for(const id of ['duration','dv','wait','required','fuel','synodic'])$(id).textContent='—';
    for(const id of ['trajectory','travelled'])$(id).removeAttribute('d');
    for(const id of ['orbit1','orbit2'])$(id).setAttribute('r',0);
    for(const id of ['origin','destination','ship'])$(id).setAttribute('visibility','hidden');
    $('clock').textContent='NO VALID TRAJECTORY';$('burns').textContent='';
    $('play').disabled=true;$('progress').disabled=true;
    return;
  }
  for(const id of ['origin','destination','ship'])$(id).removeAttribute('visibility');
}
function tick(now){
  const fraction=Math.min(1,from+(now-started)/12000);
  $('progress').value=Math.round(fraction*1000);draw(fraction);
  if(fraction===1){stop();return;}
  frame=requestAnimationFrame(tick);
}
$('preset').addEventListener('change',loadPreset);
$('mission').addEventListener('submit',e=>{e.preventDefault();calculate();});
for(const id of ['mu','r1','r2','phase','isp','mass'])$(id).addEventListener('input',()=>{$('preset').value='custom';});
$('progress').addEventListener('input',()=>{stop();if(plan)draw(Number($('progress').value)/1000);});
$('play').addEventListener('click',()=>{
  if(!plan)return;
  if(frame!==null){stop();return;}
  from=Number($('progress').value)/1000;if(from>=1)from=0;
  started=performance.now();$('play').textContent='Pause';frame=requestAnimationFrame(tick);
});
loadPreset();
