const DATA = {
 "items": [
  {
   "id": "nuc_fuel_leu",
   "name": "LEU Fuel Canister",
   "group": "Fuel",
   "text": "Low-enriched uranium. The everyday fuel: cheap, forgiving, short-lived. Small boats run on it."
  },
  {
   "id": "nuc_fuel_haleu",
   "name": "HALEU Fuel Canister",
   "group": "Fuel",
   "text": "High-assay LEU. About twice the power of LEU and a longer life, but the rods hold fewer of them."
  },
  {
   "id": "nuc_fuel_heu",
   "name": "HEU Fuel Canister",
   "group": "Fuel",
   "text": "Highly enriched naval fuel. One runs a big boat for a long time; the rods hold only one. Never stalls after a trip."
  },
  {
   "id": "nuc_fuel_mox",
   "name": "MOX Fuel Canister",
   "group": "Fuel",
   "text": "Plutonium mixed into depleted uranium. Long-lived and gentle on xenon."
  },
  {
   "id": "nuc_fuel_thmox",
   "name": "Th-MOX Fuel Canister",
   "group": "Fuel",
   "text": "Plutonium in thorium. Long-lived, steady, a little stronger than MOX."
  },
  {
   "id": "nuc_fuel_fumox",
   "name": "Fu-MOX Fuel Canister",
   "group": "Fuel",
   "text": "Plutonium in fulgurium. Strong and hot; the rods hold fewer."
  },
  {
   "id": "nuc_fuel_spent",
   "name": "Spent Fuel Canister",
   "group": "Fuel",
   "text": "Burnt out, but still full of fission products. Keep it in the cask or the cooling chamber; research outposts buy it."
  },
  {
   "id": "nuc_blanket_du",
   "name": "Depleted Uranium Blanket Canister",
   "group": "Fuel",
   "text": "Depleted uranium for the breeder blanket. Beside a running core it slowly breeds plutonium. Comes out hot."
  },
  {
   "id": "nuc_blanket_bred",
   "name": "Bred Blanket Canister",
   "group": "Fuel",
   "text": "A blanket full of bred plutonium. Deconstruct it for the plutonium."
  },
  {
   "id": "nuc_plutonium",
   "name": "Plutonium",
   "group": "Fuel",
   "text": "A sealed lead pot of plutonium. For MOX fuel. Its dust is dangerous to breathe."
  },
  {
   "id": "nuc_fuelbox",
   "name": "Fuel Box",
   "group": "Fuel",
   "text": "Steel carry box for four fresh canisters. No shielding, no cooling: not for spent fuel."
  },
  {
   "id": "nuc_cask",
   "name": "Spent Fuel Cask",
   "group": "Fuel",
   "text": "Lead-lined, water-filled drum for eight canisters. Shields spent fuel and cools a hot canister in 2-3 minutes, though hot fuel wears the lining. Keep total fissile load at 6 or under to prevent a criticality flash."
  },
  {
   "id": "nuc_coolchamber",
   "name": "Spent Fuel Cooling Chamber",
   "group": "Fuel",
   "text": "Lead-lined water pool for four canisters. Shields them and cools a hot one quickly. Mount it with a wrench."
  },
  {
   "id": "nuc_tongs",
   "name": "Fuel Tongs",
   "group": "Fuel",
   "text": "Long-reach tongs. The only safe way to move a used canister: put it in their jaws, and click a Cask or Cooling Chamber to place it straight inside."
  },
  {
   "id": "nuc_hazmat",
   "name": "NUC-3 Hazmat Coverall",
   "group": "Radiation Gear",
   "text": "PVC coverall, boots, gloves and a gas mask. Sealed against 95 % of dust on its air bottle, takes 40 % off burn, and stops 40 % of gamma."
  },
  {
   "id": "nuc_hazmat_heavy",
   "name": "NUC-7 Liquidator Suit",
   "group": "Radiation Gear",
   "text": "Rubber coverall under a lead vest, with a full-face mask and air pack. Stops 98 % of dust on air, 80 % of gamma, and 75 % of burn, but builds heat stress fast."
  },
  {
   "id": "nuc_oxygentank",
   "name": "Hazmat Air Bottle",
   "group": "Radiation Gear",
   "text": "Lead-collared air bottle. Fits hazmat suits only. The suit locker refills it."
  },
  {
   "id": "nuc_dustmask",
   "name": "Dust Mask",
   "group": "Radiation Gear",
   "text": "Keeps fallout dust out of your lungs. Gives no air."
  },
  {
   "id": "nuc_geiger",
   "name": "Survey Radiometer",
   "group": "Radiation Gear",
   "text": "Geiger counter reading in roentgen per hour, with a range switch. If the needle pegs, switch up. Needs a battery cell."
  },
  {
   "id": "nuc_dosimeter",
   "name": "Dosimeter Badge",
   "group": "Radiation Gear",
   "text": "Adds up your dose. Click to read it; it beeps past a deadly dose. A medic can clear it."
  },
  {
   "id": "nuc_radmonitor",
   "name": "Area Radiation Monitor",
   "group": "Radiation Gear",
   "text": "Wall-mounted Geiger tube. Shows its room's dose rate, alarms over its setpoint, and puts both on wires."
  },
  {
   "id": "nuc_alphaprobe",
   "name": "Alpha Probe",
   "group": "Radiation Gear",
   "text": "Reads plutonium dust on the floor, which a radiometer can't see. Click to read the room."
  },
  {
   "id": "nuc_pda",
   "name": "Reactor PDA",
   "group": "Radiation Gear",
   "text": "Rugged handheld dosimeter. With a reactor link chip in its second slot it reads the plant by radio. Needs a battery cell."
  },
  {
   "id": "nuc_pdachip",
   "name": "Reactor Link Chip",
   "group": "Radiation Gear",
   "text": "Goes in the reactor PDA's second slot. Links it to your sub's reactor."
  },
  {
   "id": "nuc_ki",
   "name": "Potassium Iodide Tablets",
   "group": "Medical And Decon",
   "text": "Fills the thyroid with clean iodine, so breathed-in contamination does half the harm for a while. Useless against gamma."
  },
  {
   "id": "nuc_pblue",
   "name": "Prussian Blue Capsules",
   "group": "Medical And Decon",
   "text": "Binds radioactive caesium taken into the body so it leaves. Slowly brings radiation sickness down."
  },
  {
   "id": "nuc_zndtpa",
   "name": "Zn-DTPA Injection",
   "group": "Medical And Decon",
   "text": "Binds plutonium taken into the body so it leaves. Does nothing against gamma."
  },
  {
   "id": "nuc_radioprotector",
   "name": "Radioprotector",
   "group": "Medical And Decon",
   "text": "One shot halves the harm from gamma for about ten minutes. Works best under a suit."
  },
  {
   "id": "nuc_wipes",
   "name": "Decon Wipes",
   "group": "Medical And Decon",
   "text": "A pack of ten. Each takes some of the dust off one person, without a booth, and leaves a used wipe."
  },
  {
   "id": "nuc_spraybottle",
   "name": "Decon Spray Bottle",
   "group": "Medical And Decon",
   "text": "Concentrated soap. Each squirt takes a good part of the dust off skin and suit. Five squirts."
  },
  {
   "id": "nuc_soapwater",
   "name": "Soap Water Canister",
   "group": "Medical And Decon",
   "text": "Decontamination solution for the decon booth and the sprayer pack."
  },
  {
   "id": "nuc_decon",
   "name": "Decon Booth",
   "group": "Medical And Decon",
   "text": "Walk-in shower frame. Set it up with a wrench, load soap water, step in and get washed."
  },
  {
   "id": "nuc_sprayerpack",
   "name": "Sprayer Pack",
   "group": "Medical And Decon",
   "text": "Back frame with two soap water tanks and an air tank. Wear it in the bag slot, spray with the decon lance."
  },
  {
   "id": "nuc_sprayer",
   "name": "Decon Lance",
   "group": "Medical And Decon",
   "text": "Hand piece of the sprayer pack. Hold LMB to wash away glowing contamination dust in rooms and clean other crewmates in the spray."
  },
  {
   "id": "nuc_wastebag",
   "name": "Radioactive Waste Bag",
   "group": "Medical And Decon",
   "text": "Holds six dirty things and keeps their dust in. Research outposts buy a full one."
  },
  {
   "id": "nuc_agent_co2",
   "name": "CO2 Cylinder",
   "group": "Fire And Repair",
   "text": "Cheap agent for the reactor's fire system. Smothers the fire by pushing the air out, along with anyone still inside."
  },
  {
   "id": "nuc_agent_fm200",
   "name": "FM-200 Cylinder",
   "group": "Fire And Repair",
   "text": "Clean agent for the reactor's fire system. Puts the fire out and leaves the air breathable. The room won't catch again for a short while."
  },
  {
   "id": "nuc_agent_novec",
   "name": "Novec 1230 Cylinder",
   "group": "Fire And Repair",
   "text": "Newer clean agent for the reactor's fire system. Safer than FM-200, dearer and harder to find. Holds the room longer."
  },
  {
   "id": "nuc_agent_halon",
   "name": "Halon Cylinder",
   "group": "Fire And Repair",
   "text": "An old halon bottle from a wreck. Banned long ago, still works. Holds the room longest and never stings. Not sold anywhere."
  },
  {
   "id": "nuc_classd",
   "name": "Class D Extinguisher",
   "group": "Fire And Repair",
   "text": "Salt powder for burning metal. The only thing that puts a metal fire out. Weak against ordinary fires."
  },
  {
   "id": "nuc_diesel",
   "name": "Diesel Can",
   "group": "Fire And Repair",
   "text": "Fuel for the reactor's emergency generator. One can runs it for about six minutes. Empty, it's scrap."
  },
  {
   "id": "nuc_part_bearing",
   "name": "Ball Bearing",
   "group": "Fire And Repair",
   "text": "Spare part. For pump and turbine bearings. Hold it at the reactor and use it when a work order asks for it."
  },
  {
   "id": "nuc_part_impeller",
   "name": "Pump Impeller",
   "group": "Fire And Repair",
   "text": "Spare part. For a worn coolant pump. Hold it at the reactor and use it when a work order asks for it."
  },
  {
   "id": "nuc_part_servo",
   "name": "Governor Servo Valve",
   "group": "Fire And Repair",
   "text": "Spare part. For a hunting turbine governor. Hold it at the reactor and use it when a work order asks for it."
  },
  {
   "id": "nuc_part_sealant",
   "name": "Steam Pipe Sealant",
   "group": "Fire And Repair",
   "text": "Spare part. For leaky condenser and steam joints. Hold it at the reactor and use it when a work order asks for it."
  },
  {
   "id": "nuc_part_descaler",
   "name": "Descaling Compound",
   "group": "Fire And Repair",
   "text": "Spare part. For a fouled steam generator. Hold it at the reactor and use it when a work order asks for it."
  },
  {
   "id": "nuc_part_sensorhead",
   "name": "Sensor Head",
   "group": "Fire And Repair",
   "text": "Spare part. For a dead temperature channel. Hold it at the reactor and use it when a work order asks for it."
  },
  {
   "id": "nuc_cleaner",
   "name": "Reactor Cleaner",
   "group": "Fire And Repair",
   "text": "Caustic soda for a coolant loop with ballast flora in it. Hold it at the reactor and use it, then exchange the coolant."
  },
  {
   "id": "nuc_cartridge",
   "name": "Coolant Cleanup Cartridge",
   "group": "Fire And Repair",
   "text": "Filters the coolant of stronger fuels. Hold it at the reactor and use it; the old one comes out."
  },
  {
   "id": "nuc_heavywater",
   "name": "Heavy Water Canister",
   "group": "Fire And Repair",
   "text": "Heavy water for the reactor's heavy water slots. Research outposts buy it back."
  },
  {
   "id": "nuc_rtg",
   "name": "RTG Cell",
   "group": "Fire And Repair",
   "text": "A battery cell that never runs down. In a charging dock it feeds the grid. A little radioactive."
  },
  {
   "id": "nuc_d2ostill",
   "name": "Heavy Water Still",
   "group": "Fire And Repair",
   "text": "Slowly makes heavy water from seawater. Needs a lot of power. Mount it with a wrench and wire it."
  },
  {
   "id": "nuc_samplekit",
   "name": "Coolant Sample Kit",
   "group": "Fire And Repair",
   "text": "Hold it at the reactor to draw a sample: dirt, activity, growth and tritium. Ten samples."
  },
  {
   "id": "nuc_handbook",
   "name": "RX-1 Reactor Operation Manual",
   "group": "Books",
   "text": "The yellow book: standing the reactor watch, SKALA, alarms, fuel and upgrades. Hold it and right-click to read."
  },
  {
   "id": "nuc_book_repair",
   "name": "FM-92 Plant Repair Manual",
   "group": "Books",
   "text": "The green book: faults, work orders, fitting parts and steam leaks. Hold it and right-click to read."
  },
  {
   "id": "nuc_book_crew",
   "name": "Crew Manual LSA & FFA",
   "group": "Books",
   "text": "The red book, for every hand: living next to a reactor, fire and life-saving gear. Hold it and right-click to read."
  },
  {
   "id": "nuc_book_medicine",
   "name": "NAVMED R-4 Medical Manual",
   "group": "Books",
   "text": "The Doc's white book: doses, symptoms and what to give. Hold it and right-click to read."
  },
  {
   "id": "nuc_book_decon",
   "name": "DC-2 Decon Manual",
   "group": "Books",
   "text": "The blue book: dust, suits, hot compartments and cleaning up. Hold it and right-click to read."
  }
 ],
 "tiles": [
  {
   "colour": "Red",
   "name": "SCRAM",
   "text": "every rod is in. The log names the cause."
  },
  {
   "colour": "Red",
   "name": "HIGH POWER",
   "text": "power over the top of the scale. Trips just above."
  },
  {
   "colour": "Red",
   "name": "HIGH SUR",
   "text": "power rising too fast. Ease the rods back."
  },
  {
   "colour": "White",
   "name": "ROD BLOCK",
   "text": "rising fast: the rods wait for you."
  },
  {
   "colour": "Red",
   "name": "LOW FLOW",
   "text": "not enough coolant for the power. Pumps!"
  },
  {
   "colour": "Amber",
   "name": "PZR PRESSURE",
   "text": "primary pressure out of band."
  },
  {
   "colour": "Red",
   "name": "PORV OPEN",
   "text": "the relief valve is venting the primary."
  },
  {
   "colour": "Red",
   "name": "LOW SUBCOOL",
   "text": "the primary is close to boiling."
  },
  {
   "colour": "Red",
   "name": "HIGH TEMP",
   "text": "the hottest fuel is too hot."
  },
  {
   "colour": "Red",
   "name": "PRE-TRIP",
   "text": "a trip is counting down."
  },
  {
   "colour": "Red",
   "name": "TURBINE TRIP",
   "text": "the turbine tripped on its own."
  },
  {
   "colour": "White",
   "name": "TURBINE OFF",
   "text": "stopped, nothing wrong."
  },
  {
   "colour": "Amber",
   "name": "TURBINE RUNBACK",
   "text": "short of heat or steam: it unloads."
  },
  {
   "colour": "Amber",
   "name": "PLANT FAULT",
   "text": "something found. FAULTS at SKALA, then the green book."
  },
  {
   "colour": "White",
   "name": "ON ACCUMULATOR",
   "text": "the turbine is on stored steam."
  },
  {
   "colour": "Red",
   "name": "ACCUMULATOR LOW",
   "text": "stored steam nearly gone."
  },
  {
   "colour": "Amber",
   "name": "SG LEVEL LOW",
   "text": "the steam generator is short of water."
  },
  {
   "colour": "White",
   "name": "STEAM DUMP OPEN",
   "text": "spare steam going to the condenser."
  },
  {
   "colour": "Red",
   "name": "HIGH VOLTS",
   "text": "too much voltage. Junction boxes next."
  },
  {
   "colour": "Amber",
   "name": "ON BATTERY",
   "text": "the sub is on batteries."
  },
  {
   "colour": "Red",
   "name": "BATTERY LOW",
   "text": "not much left. Restart."
  },
  {
   "colour": "Red",
   "name": "SAFETY INJECTION",
   "text": "emergency water into the primary."
  },
  {
   "colour": "Red",
   "name": "FAILED FUEL",
   "text": "broken cladding. The room is getting hot."
  },
  {
   "colour": "White",
   "name": "XENON TRANSIENT",
   "text": "the core may not restart yet."
  },
  {
   "colour": "Amber",
   "name": "LOW FUEL",
   "text": "the core is nearly burnt out, or empty."
  },
  {
   "colour": "White",
   "name": "BATTLE SHORT",
   "text": "the trips are off."
  },
  {
   "colour": "Red",
   "name": "HOT",
   "text": "orange-white glow. Never pull it."
  },
  {
   "colour": "Amber",
   "name": "WARM",
   "text": "dull red glow. Still too hot for air or the cask."
  },
  {
   "colour": "White",
   "name": "SAFE TO PULL",
   "text": "no glow. Tongs, then the cask."
  }
 ],
 "shots": [
  "00-plant.png",
  "01-console.png",
  "02-switchboard.png",
  "03-skala.png",
  "04-coremap.png",
  "05-alarms.png",
  "06-bridge.png",
  "07-pda.png",
  "08-book.png",
  "10-fuel.png",
  "11-radiation.png",
  "12-medical.png",
  "13-fire-repair.png",
  "14-books.png"
 ]
};
