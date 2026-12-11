using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Interceptor.Core.Datasets;

namespace Interceptor.Core.Modules;

/// <summary>OpenAPI 3.1 consumer document built from the validated module catalog.
/// Serializer metadata is the schema source; no hand-maintained model schemas.</summary>
public static class DatasetOpenApi
{
    private static readonly JsonSerializerOptions Options=new(JsonSerializerDefaults.Web)
    {
        TypeInfoResolver=new DefaultJsonTypeInfoResolver(),
        NumberHandling=JsonNumberHandling.Strict
    };

    public static JsonObject Create(ModuleCatalog catalog)
    {
        var document=JsonNode.Parse("""
{
  "openapi": "3.1.0",
  "info": {
    "title": "InterceptorTGUI normalized Dataset API",
    "version": "1.0.0",
    "description": "Read-only normalized Dataset API. Model schemas are generated from registered CLR contracts at startup. Legacy and administration endpoints are not included."
  },
  "servers": [
    {
      "url": "/"
    }
  ],
  "security": [
    {
      "ReadKey": []
    }
  ],
  "paths": {
    "/api/v1/datasets": {
      "get": {
        "operationId": "listDatasetDefinitions",
        "responses": {
          "200": {
            "description": "Success",
            "content": {
              "application/json": {
                "schema": {
                  "type": "array",
                  "items": {
                    "$ref": "#/components/schemas/DatasetDefinition"
                  }
                }
              }
            }
          },
          "401": {
            "description": "Read key required"
          }
        }
      }
    },
    "/api/v1/datasets/{module}/{name}": {
      "get": {
        "operationId": "getDataset",
        "parameters": [
          {
            "name": "module",
            "in": "path",
            "required": true,
            "schema": {
              "type": "string"
            }
          },
          {
            "name": "name",
            "in": "path",
            "required": true,
            "schema": {
              "type": "string"
            }
          }
        ],
        "responses": {
          "200": {
            "description": "Success",
            "content": {
              "application/json": {
                "schema": {
                  "type": "array",
                  "items": {
                    "$ref": "#/components/schemas/DatasetRecord"
                  }
                }
              }
            }
          },
          "401": {
            "description": "Read key required"
          },
          "404": {
            "description": "Unknown dataset"
          }
        }
      }
    },
    "/api/v1/datasets/{module}/{name}/feed": {
      "get": {
        "operationId": "subscribeDataset",
        "parameters": [
          {
            "name": "module",
            "in": "path",
            "required": true,
            "schema": {
              "type": "string"
            }
          },
          {
            "name": "name",
            "in": "path",
            "required": true,
            "schema": {
              "type": "string"
            }
          }
        ],
        "description": "SSE data lines contain DatasetFeedFrame JSON. Reset, snapshot*, ready, then upsert/remove. Revisions are global and may have gaps. Reconnect for a fresh baseline.",
        "responses": {
          "200": {
            "description": "Server-sent events",
            "content": {
              "text/event-stream": {
                "schema": {
                  "type": "string"
                }
              }
            }
          },
          "401": {
            "description": "Read key required"
          },
          "404": {
            "description": "Unknown dataset"
          }
        }
      }
    }
  },
  "components": {
    "securitySchemes": {
      "ReadKey": {
        "type": "http",
        "scheme": "bearer"
      }
    },
    "schemas": {}
  }
}
""")!.AsObject();
        var schemas=document["components"]!["schemas"]!.AsObject();
        AddType(schemas,"StreamIdentity",typeof(StreamIdentity));
        AddType(schemas,"DatasetDefinition",typeof(DatasetDefinition));
        AddType(schemas,"ModuleDescriptor",typeof(ModuleDescriptor));
        var variants=new JsonArray();
        foreach(var registration in catalog.Registrations)
        {
            var definition=registration.Definition;
            var model=registration.Normalizer.Model;
            AddType(schemas,model,registration.ValueType);
            var record=JsonNode.Parse("""
{"type":"object","required":["module","name","schemaVersion","identity","generation","revision","dataUpdatedAt","value"],"properties":{"module":{},"name":{},"schemaVersion":{},"identity":{"$ref":"#/components/schemas/StreamIdentity"},"generation":{"type":"integer"},"revision":{"type":"integer"},"dataUpdatedAt":{"type":["string","null"],"format":"date-time"},"value":{}}}
""")!.AsObject();
            var properties=record["properties"]!.AsObject();
            properties["module"]=new JsonObject{["const"]=definition.Module};
            properties["name"]=new JsonObject{["const"]=definition.Dataset};
            properties["schemaVersion"]=new JsonObject{["const"]=definition.SchemaVersion};
            properties["value"]=Reference(model);
            schemas.Add(model+"Record",record);
            variants.Add(Reference(model+"Record"));
        }
        schemas.Add("DatasetRecord",new JsonObject{["oneOf"]=variants});
        schemas.Add("DatasetFeedFrame",JsonNode.Parse("""
{"type":"object","properties":{"kind":{"enum":["reset","snapshot","ready","upsert","remove"]},"revision":{"type":"integer"},"dataset":{"anyOf":[{"$ref":"#/components/schemas/DatasetRecord"},{"type":"null"}]},"identity":{"anyOf":[{"$ref":"#/components/schemas/StreamIdentity"},{"type":"null"}]}},"required":["kind","revision","dataset","identity"]}
"""));
        document["paths"]!.AsObject().Add("/api/v1/module-catalog",JsonNode.Parse("""
{"get":{"operationId":"listModules","responses":{"200":{"description":"Registered modules","content":{"application/json":{"schema":{"type":"array","items":{"$ref":"#/components/schemas/ModuleDescriptor"}}}}},"401":{"description":"Read key required"}}}}
"""));
        return document;
    }

    private static JsonObject Reference(string name)=>new(){["$ref"]="#/components/schemas/"+name};

    private static void AddType(JsonObject schemas,string name,Type type)
    {
        var schema=Options.GetJsonSchemaAsNode(type,new JsonSchemaExporterOptions{TreatNullObliviousAsNonNullable=true});
        // Exporter references are relative to its generated schema root. Rebase them
        // before embedding that root in an OpenAPI component.
        Rebase(schema,"#/components/schemas/"+name);
        schemas.Add(name,schema);
    }

    private static void Rebase(JsonNode? node,string prefix)
    {
        if(node is JsonObject obj)
        {
            if(obj["$ref"] is JsonValue value&&value.TryGetValue<string>(out var reference)&&reference.StartsWith('#'))
                obj["$ref"]=prefix+reference[1..];
            foreach(var property in obj.ToArray())Rebase(property.Value,prefix);
        }
        else if(node is JsonArray array)foreach(var item in array)Rebase(item,prefix);
    }
}
