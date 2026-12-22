#!/usr/bin/env python3
"""Writes GameData/scenarios/sol-empire/colonies.json: the Sol Empire UI test start (ten colonies, 107 ships in 22 fleets).
Edit the colony list below and run it again; the JSON is the scenario."""
import json, random
random.seed(2050)
import os
OUT=os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'Pulsar4X', 'GameData', 'scenarios', 'sol-empire') + os.sep

FUEL={'courier':'hydrolox','freighter':'methalox','colony-ship':'methalox','tanker':'methalox','gunship':'ntp','dropship':'ntp',
      'starship':'methalox','surveyor':'methalox','miner':'methalox','sensorsat':None}
FULL, HALF, LOW, DRY = 20000000, 2000, 150, 0

def ship(design, name, fuel=FULL, cargo=None, captain='seated'):
    s={'DesignId':'default-ship-design-'+design,'Name':name}
    c=[]
    if FUEL[design] and fuel>0: c.append({'Id':FUEL[design],'Amount':fuel,'Type':'byVolume'})
    if cargo: c+=cargo
    if c: s['Cargo']=c
    if design=='sensorsat' or captain=='none': s['NoCaptain']=True
    elif captain=='ashore': s['CaptainAshore']=True
    return s

def names(prefix, n, start=1):
    roman=['I','II','III','IV','V','VI','VII','VIII','IX','X','XI','XII','XIII','XIV','XV']
    return [f'{prefix} {roman[i+start-1]}' for i in range(n)]

def fuel_mix(i):
    # Most ships full, some half, a few nearly dry: the fuel figures and warnings get exercised.
    return [FULL,FULL,FULL,HALF,FULL,LOW,FULL,FULL,HALF,FULL][i%10]

def capt_mix(i):
    return 'ashore' if i%7==3 else 'seated'

def fleet(name, design, prefix, n, cargo=None, start=1):
    return {'Name':name,'Ships':[ship(design, nm, fuel_mix(i), cargo, capt_mix(i)) for i,nm in enumerate(names(prefix,n,start))]}

def mixed(name, items):
    return {'Name':name,'Ships':[ship(*it) if isinstance(it,tuple) else it for it in items]}

I=lambda i,n:{'Id':'default-design-'+i,'Amount':n}
C=lambda i,n,t=None:({'Id':i,'Amount':n} if t is None else {'Id':i,'Amount':n,'Type':t})
GOODS=[C('consumer-goods',300),C('medical-supplies',100),C('luxury-goods',60),C('food',200000)]
BASE=[I('infrastructure-mars',20),I('warehouse-prefab',1),I('logistics-office',1)]
POWER=[I('fission-plant-4',1),I('grid-battery-50t',1)]

colonies=[
 # Tranquility Yards: Luna's shipyard and the Home Guard; busy, powered, full stores.
 dict(id='luna',name='Tranquility Yards',body='Luna',pop=60000,crew=60,
      inst=BASE+POWER+[I('fission-plant-4',2),I('factory',3),I('shipyard',1),I('spaceport',1),I('farm-small',2),I('fuel-tank-3000',2),I('research-lab',1)],
      cargo=GOODS+[C('iron',400000),C('stainless-steel',80000),C('aluminium',40000),C('methalox',5000000,'byCount'),C('ntp',2000000,'byCount')],
      fleets=[fleet('Home Guard','gunship','Bulwark',8),
              fleet('Lunar Freight Line','freighter','Selene Hauler',6,[C('iron',20000)]),
              mixed('Lunar Couriers',[('courier','Swift Wind',FULL),('courier','Swift Rain',HALF),('courier','Swift Ember',LOW)])]),
 # Caloris Forge: Mercury's heavy industry, short of power on purpose (factories, small plant).
 dict(id='mercury',name='Caloris Forge',body='Mercury',pop=25000,crew=20,
      inst=BASE+[I('fission-plant-4',1),I('factory',4),I('iron-mine',2),I('copper-mine',2),I('farm-small',1)],
      cargo=GOODS+[C('iron',150000),C('copper',60000),C('fissile-fuels',10)],
      fleets=[fleet('Caloris Ore Train','miner','Furnace',5),
              fleet('Sunward Tankers','tanker','Helios Tanker',3)]),
 # Ishtar Aerostat: Venus, small, no farm: food runs down.
 dict(id='venus',name='Ishtar Aerostat',body='Venus',pop=4000,crew=10,
      inst=BASE+POWER+[I('ice-mine',1)],
      cargo=[C('consumer-goods',40),C('food',5000),C('water',100000)],
      fleets=[mixed('Cloud Pickets',[('sensorsat','Ishtar Eye I'),('sensorsat','Ishtar Eye II'),('surveyor','Aphrodite Survey',HALF)])]),
 # Piazzi Station: Ceres, the belt's mining base.
 dict(id='ceres',name='Piazzi Station',body='Ceres',pop=18000,crew=30,
      inst=BASE+POWER+[I('auto-mine',3),I('ice-mine',2),I('farm-small',1),I('fuel-tank-3000',1)],
      cargo=GOODS+[C('water',400000),C('methalox',2000000,'byCount')],
      fleets=[fleet('Belt Prospectors','miner','Ceres Digger',6,start=1),
              fleet('Belt Survey Wing','surveyor','Piazzi Survey',4),
              fleet('Belt Freight','freighter','Ceres Mule',4,[C('water',30000)])]),
 # Vesta Quarry: a bare outpost with no infrastructure: output warnings.
 dict(id='vesta',name='Vesta Quarry',body='Vesta',pop=800,crew=5,
      inst=[I('warehouse-prefab',1),I('auto-mine',2),I('fission-plant-4',1)],
      cargo=[C('food',8000),C('consumer-goods',10)],
      fleets=[mixed('Quarry Tenders',[('miner','Rheasilvia',LOW),('tanker','Vesta Fuel',HALF)])]),
 # Ganymede Hub: the Jovian capital; the biggest fleets.
 dict(id='ganymede',name='Ganymede Hub',body='Ganymede',pop=120000,crew=120,
      inst=BASE+POWER+[I('fission-plant-4',3),I('factory',3),I('farm-small',4),I('ice-mine',2),I('spaceport',1),I('shipyard',1),I('research-lab',2),I('fuel-tank-3000',2)],
      cargo=GOODS+[C('iron',200000),C('water',600000),C('methalox',4000000,'byCount'),C('ntp',3000000,'byCount')],
      fleets=[fleet('Jovian Patrol','gunship','Thunderer',10),
              fleet('Jovian Freight','freighter','Galilean Trader',6,[C('food',40000)]),
              fleet('Ice Haulers','tanker','Ganymede Tanker',4),
              mixed('Jovian Assault Group',[('dropship','Talon I'),('dropship','Talon II'),('dropship','Talon III',HALF),('gunship','Aegis',FULL)])]),
 # Valhalla Base: Callisto, a naval station.
 dict(id='callisto',name='Valhalla Base',body='Callisto',pop=15000,crew=50,
      inst=BASE+POWER+[I('farm-small',1),I('fuel-tank-3000',1)],
      cargo=GOODS+[C('ntp',1000000,'byCount')],
      fleets=[fleet('Valhalla Squadron','gunship','Einherjar',6),
              mixed('Valhalla Reserve',[('gunship','Mjolnir',DRY,None,'ashore'),('gunship','Gungnir',LOW,None,'ashore'),('dropship','Sleipnir',HALF)])]),
 # Europa Deep: science colony under the ice.
 dict(id='europa',name='Europa Deep',body='Europa',pop=9000,crew=15,
      inst=BASE+POWER+[I('ice-mine',2),I('research-lab',2),I('farm-small',1)],
      cargo=GOODS+[C('water',300000)],
      fleets=[mixed('Deep Survey Group',[('surveyor','Conamara',FULL),('surveyor','Pwyll',FULL),('surveyor','Thera',LOW),
                                         ('sensorsat','Europa Watch I'),('sensorsat','Europa Watch II'),('sensorsat','Europa Watch III'),('sensorsat','Europa Watch IV')])]),
 # Titan Refinery: Saturn's fuel works and the colony fleet.
 dict(id='titan',name='Titan Refinery',body='Titan',pop=40000,crew=40,
      inst=BASE+POWER+[I('fission-plant-4',1),I('factory',2),I('fuel-tank-3000',3),I('farm-small',2),I('ice-mine',1)],
      cargo=GOODS+[C('methalox',8000000,'byCount'),C('hydrocarbons',100000)],
      fleets=[fleet('Saturn Patrol','gunship','Kronos',6),
              fleet('Methane Tankers','tanker','Kraken Tanker',5),
              mixed('Colony Flotilla',[('colony-ship','New Horizon'),('colony-ship','Second Chance',HALF),('colony-ship','Far Shore',FULL,None,'ashore')])]),
 # Enceladus Wells: water for the outer system, and the deep-space expedition.
 dict(id='enceladus',name='Enceladus Wells',body='Enceladus',pop=6000,crew=25,
      inst=BASE+POWER+[I('ice-mine',3)],
      cargo=[C('food',60000),C('consumer-goods',80),C('water',900000)],
      fleets=[mixed('Outer Expedition',[('starship','Odyssey'),('starship','Endeavour',HALF),('starship','Pioneer',FULL,None,'ashore'),
                                        ('courier','Messenger',LOW),('sensorsat','Tiger Stripe I'),('sensorsat','Tiger Stripe II')]),
              fleet('Plume Haulers','tanker','Plume Tanker',3)]),
]

out=[]
total=0
for c in colonies:
    p={'UniqueID':'colony-empire-'+c['id'],'Name':c['name'],'UseName':True,'StartingPopulation':c['pop'],'StartingCrewPool':c['crew'],
       'Body':c['body'],'System':'system-sol','Installations':c['inst'],'Cargo':c['cargo'],'Fleets':c['fleets']}
    total+=sum(len(f['Ships']) for f in c['fleets'])
    out.append({'Type':'Colony','Payload':p})
json.dump(out,open(OUT+'colonies.json','w'),indent=2)
print('ships',total,'colonies',len(out))
