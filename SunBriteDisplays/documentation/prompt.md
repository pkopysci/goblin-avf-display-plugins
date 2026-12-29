# VerdanaV4Tcp Display Plugin

This will be  a GCU AV Framework plugin similar to other display control plugins in this solution. It will implement power on/off controls for a Verdana 4 Sunbrite display.

The specific display that will be controlled by this plugin is the [SunBrite Veranda 4 HDR SB-V4-55-BL](https://www.sunbritetv.com/veranda-full-shade-outdoor-tvs/55-veranda-4-series-smart-outdoor-tv-full-shade-4k-uhd-hdr-sb-v4-55-bl/)

## Device API Documentation
the **Verana_4_Owners_Manual.pdf** that is attached to this prompt contains all IP control protocol information for the device. 

### Special API Considerations
- The Sunbrite Veranda series 4 displays require a *Encryption Protocol for IPControl Message Exchange*, as described on page 86 of the included pdf. This must be implemented when creating the command logic. For now assume the alphanumeric password shown on the display settings menu is V00T9UZ3. This will be set dynamically later on.

- This device uses **Wake On Lan (WOL)** for remote power on control. This must be implemented, keeping in mind the network structure of a Crestron control processor subnet vs LAN connection.

- The root class must implement  *BaseDevice*, *IDisplayDevice* from the gcu_hardware_service package at a minimum. Implement other interfaces as necessary when creating display control commands. reference other display plugins in this solution when determining what interfaces are necessary.

## Development & Deplyment Environment
- Must use NET 8.0
- Project must be a .NEt 8.0 Class Library
- Will run on a [Crestron CP4N Processor](https://www.crestron.com/Products/Catalog/Control-and-Management/Control-System/Rack-Mount/CP4N)

## Code Habits
- All methods will have XML comment documentation with a description of functionality, argument definitions, return value definitions, and information on any exceptions that are thrown.
- Maintain a good separation of tasks and SOLID programing design principles.
- Do not download any third party nuget packages. If .NET or the included packages do not contain a necessary feature, indicate what package is necessary, why it's needed, and provide a link to the NuGet website information on that package. Wait for a yes or no response from me before continuing. If a no response is given then find an alternative solution.

## Class Directory
- This class will be added to the existing SunBriteDisplays project
- the plugin entry point must be called Verdana4Tcp.cs and location in the root /SunBriteDisplays direction and the **SunBriteDisplays** namespace
- It is OK to create sub-directories and namespaces as necessary for internal helper classes
