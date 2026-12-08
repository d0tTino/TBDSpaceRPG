import { planTransfer, flightState } from '../src/MissionDesign/transfer.mjs';

function runRegression(planTransfer,flightState) {
  const au=149597870.7,mu=132712440018,day=86400;
  const earthMars={mu,originRadius:au,destinationRadius:1.523679*au,phaseDegrees:0};
  const p=planTransfer(earthMars), rev=planTransfer({...earthMars,originRadius:earthMars.destinationRadius,destinationRadius:au});
  let passed=0;
  const check=(v,label)=>{if(!v)throw new Error(label);passed++;};
  const near=(a,b,t)=>Math.abs(a-b)<t;
  const distance=(a,b)=>Math.hypot(a.x-b.x,a.y-b.y);
  check(near(p.duration/day,258.86,0.1),"Earth Mars duration");
  check(near(p.deltaV,5.59,0.05),"Earth Mars delta-v");
  check(near(p.requiredPhase*180/Math.PI,44.34,0.2),"Earth Mars phase");
  check(p.departureBurn>0&&p.arrivalBurn>0,"outward burns");
  check(rev.departureBurn<0&&rev.arrivalBurn<0,"inward burns");
  check(near(rev.deltaV,p.deltaV,1e-10),"reciprocal delta-v");
  check(near(rev.duration,p.duration,1e-6),"reciprocal duration");
  check(near(p.synodicPeriod/day,779.94,0.3),"synodic period");
  for(const q of [p,rev]){
    check(distance(flightState(q,0).ship,flightState(q,0).origin)<1e-5,"departure position");
    check(distance(flightState(q,1).ship,flightState(q,1).destination)<1e-5,"arrival rendezvous");
    const at=flightState(q,.5);
    check(Math.hypot(at.ship.x,at.ship.y)>Math.min(q.r1,q.r2)&&Math.hypot(at.ship.x,at.ship.y)<Math.max(q.r1,q.r2),"intermediate radius");
    const actual=q.currentPhase+(q.n2-q.n1)*q.wait-q.requiredPhase;
    check(Math.abs(Math.sin(actual/2))<1e-10,"launch window phase");
  }
  check(planTransfer({...earthMars,phaseDegrees:p.requiredPhase*180/Math.PI}).wait<1e-5,"immediate window");
  check(p.propellant>0&&p.propellant<p.wetMass,"propellant bounds");
  check(planTransfer({...earthMars,isp:900}).propellant<p.propellant,"specific impulse");
  for(const invalid of [{mu:0},{originRadius:0},{destinationRadius:au},{isp:NaN},{wetMass:-1},{phaseDegrees:Infinity}]){
    let rejected=false;try{planTransfer({...earthMars,...invalid});}catch(e){rejected=e instanceof RangeError;}check(rejected,"invalid input");
  }
  let rejected=false;try{flightState(p,1.1);}catch(e){rejected=e instanceof RangeError;}check(rejected,"invalid flight time");
  return {passed,earthMars:{days:p.duration/day,deltaV:p.deltaV,phase:p.requiredPhase*180/Math.PI,waitDays:p.wait/day,propellant:p.propellant,synodicDays:p.synodicPeriod/day},returnTrip:{days:rev.duration/day,deltaV:rev.deltaV,phase:rev.requiredPhase*180/Math.PI}};
}

console.log(JSON.stringify(runRegression(planTransfer, flightState),null,2));
