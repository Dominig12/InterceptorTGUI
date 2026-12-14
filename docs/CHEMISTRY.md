# BlueMoon ChemDispenser (v1)
Enable the authorized `ChemDispenser` interface and actions locally. Dataset: `chemistry/dispenser`, typed key `DatasetKeys.ChemDispenser`. 
Actions: `amount` (target, visible preset), `dispense` (reagent, ckey), `store` and `unstore` (id, DM type path). Use the existing action target/receipt API. Keep the chemical tab visible and search empty; ambiguous duplicate buttons fail closed. Wait for observed state changes after each action; dispatched is not confirmation of synthesis. No built-in recipe asset is required.
Temperature and reaction-in-progress are not exported by the current dispenser TGUI. Never fabricate these values. No clearing, hidden game messages or arbitrary actions.
