---
DocumentId: MF-PROC-0418
Title: MX-400 Pressure Sensor Replacement
PlantId: Antwerp
DocumentStatus: Current
AllowedGroupIds: [Production, Quality]
Revision: 3
SourceUri: https://procedures.morrowfield.example/MF-PROC-0418
---

# MX-400 Pressure Sensor Replacement

Fictional content, written for a course demonstration. It is not real manufacturing or safety guidance.

Applies to MX-400 fluid-handling lines at the Antwerp plant.

## Section 1: Prepare the line

1. Stop the line from the MX-400 operator panel and wait for the pressure display to reach zero.
2. Close isolation valve V-12 and fit the blue lockout tag.
3. Write the line number and the old sensor serial number in the maintenance log.

## Section 2: Remove the old sensor

1. Disconnect the sensor cable at connector P3.
2. Loosen the retaining nut and lift the sensor straight out of the port.
3. Inspect the port seat and discard the old seal ring.

## Section 3: Fit the new sensor

1. Fit a new seal ring and seat the sensor squarely in the port.
2. Tighten the retaining nut to 9 Nm, which is the Antwerp adapter-plate value. Do not go past 9 Nm.
3. Reconnect connector P3 and remove the lockout tag.

## Section 4: Confirm the new sensor settles

1. Reset the measurement loop at line controller LC-2 before the line is pressurized. The Antwerp lines will not accept a new sensor without this reset.
2. Open valve V-12 slowly and run a 30-minute soak test at the standby setpoint.
3. Watch the pressure trace on the operator panel. A healthy sensor holds within 2 kPa of the line setpoint.
4. If the trace wanders, creeps upward, or will not settle inside that band, repeat the loop reset at LC-2 and run the soak test again.
5. Close the job in the maintenance log and note the soak test result.