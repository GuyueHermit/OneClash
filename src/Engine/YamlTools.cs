using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;
using Mapping=YamlDotNet.RepresentationModel.YamlMappingNode;
using Sequence=YamlDotNet.RepresentationModel.YamlSequenceNode;

namespace OneClash.Engine;

// Treat YAML as data. Bound aliases and depth before constructing a tree or expanding merge keys.
internal static class YamlTools
{
    public static YamlScalarNode S(string value) => new(value){ Style=ScalarStyle.DoubleQuoted };
    public static YamlScalarNode N(int value) => new(value.ToString(CultureInfo.InvariantCulture)){Style=ScalarStyle.Plain};
    public static YamlScalarNode B(bool value) => new(value?"true":"false"){Style=ScalarStyle.Plain};
    public static Sequence Strings(IEnumerable<string> names)=>new(names.Select(s=>(YamlNode)S(s)));
    public static YamlNode? Get(this Mapping m,string key)=>m.Children.TryGetValue(key,out var node)?node:null;
    public static Mapping? Map(this Mapping m,string key)=>m.Get(key) as Mapping;
    public static Sequence? Seq(this Mapping m,string key)=>m.Get(key) as Sequence;
    public static string Str(this YamlNode? s)=> (s as YamlScalarNode)?.Value??"";
    public static string Text(this Mapping m,string key)=>m.Get(key).Str();
    public static void Set(this Mapping m,string key,YamlNode value)=>m.Children[key]=value;

    public static string ToYaml(this YamlNode root)
    {
        using var buffer=new StringWriter(CultureInfo.InvariantCulture);
        new YamlStream(new YamlDocument(root)).Save(buffer,false);
        if(buffer.GetStringBuilder().Length>32*1024*1024) throw new UserError("展开后的配置超过限制。");
        return buffer.ToString();
    }

    public static Mapping Read(string text)
    {
        if(Encoding.UTF8.GetByteCount(text)>SubscriptionSource.Limit) throw new UserError("配置超过 8 MiB。");
        try
        {
            var parser=new Parser(new StringReader(text));
            parser.Consume<StreamStart>();
            parser.Consume<DocumentStart>();
            var root=new Reader(parser).Next(0);
            parser.Consume<DocumentEnd>();
            parser.Consume<StreamEnd>();
            if(root is Sequence seq && seq.Children.All(n=>n is Mapping)) return new Mapping{{"proxies",seq}};
            return root as Mapping ?? throw new UserError("配置应为 Clash / Mihomo YAML、节点分享链接或 Base64 订阅。");
        }
        catch(YamlException ex){ throw new UserError($"YAML 格式错误，检查第 {ex.Start.Line} 行、第 {ex.Start.Column} 列附近的内容。"); }
    }

    private sealed class Reader(IParser parser)
    {
        private readonly Dictionary<AnchorName,YamlNode> _anchors = [];
        private int _count;
        private long _chars;
        private void Charge(int depth, int size=0)
        {
            if(depth>64 || ++_count>480000 || (_chars+=size)>20*1024*1024)
                throw new UserError("YAML 嵌套过深或展开后过大。");
        }
        public YamlNode Next(int depth)
        {
            if(parser.TryConsume<AnchorAlias>(out var alias))
                return _anchors.TryGetValue(alias.Value,out var value)?Copy(value,depth):throw new UserError("YAML 包含未声明或循环的锚点。");
            Charge(depth);
            AnchorName anchor;
            YamlNode result;
            if(parser.TryConsume<Scalar>(out var scalar))
            {
                anchor=scalar.Anchor;
                Charge(depth,scalar.Value.Length);
                result=new YamlScalarNode(scalar.Value) {
                    Style=scalar.Tag.ToString() is "tag:yaml.org,2002:str" || scalar.Style!=ScalarStyle.Plain ?
                        ScalarStyle.DoubleQuoted : ScalarStyle.Plain
                };
            }
            else if(parser.TryConsume<SequenceStart>(out var ss))
            {
                anchor=ss.Anchor;
                var seq=new Sequence();
                while(!parser.TryConsume<SequenceEnd>(out _)) seq.Add(Next(depth+1));
                result=seq;
            }
            else
            {
                var ms=parser.Consume<MappingStart>();
                anchor=ms.Anchor;
                var map=new Mapping();
                var explicitKeys=new HashSet<string>(StringComparer.Ordinal);
                while(!parser.TryConsume<MappingEnd>(out _))
                {
                    var k=parser.Consume<Scalar>();
                    if(k.Value.Length>8192 || k.Value.Any(char.IsControl)) throw new UserError("YAML 包含无效键名。");
                    Charge(depth,k.Value.Length);
                    var child=Next(depth+1);
                    if(k.Value=="<<" && k.Style==ScalarStyle.Plain)
                    {
                        if(child is Sequence merges) foreach(var m in merges.Children) Merge(m);
                        else Merge(child);
                        void Merge(YamlNode n)
                        {
                            if(n is not Mapping parent) throw new UserError("YAML 合并键需要一个映射对象。");
                            foreach(var pair in parent.Children)
                                if(!map.Children.ContainsKey(pair.Key)) map.Add(pair.Key,pair.Value);
                        }
                    }
                    else
                    {
                        if(!explicitKeys.Add(k.Value)) throw new UserError($"YAML 第 {k.Start.Line} 行存在重复字段。");
                        map.Set(k.Value,child);
                    }
                }
                result=map;
            }
            if(!anchor.IsEmpty) _anchors[anchor]=result;
            return result;
        }

        private YamlNode Copy(YamlNode node,int depth)
        {
            Charge(depth);
            if(node is YamlScalarNode s)
            {
                Charge(depth,s.Value?.Length??0);
                return new YamlScalarNode(s.Value){Style=s.Style};
            }
            if(node is Sequence seq) return new Sequence(seq.Children.Select(n=>Copy(n,depth+1)));
            var result=new Mapping();
            foreach(var kv in ((Mapping)node).Children)
            {
                var key=kv.Key.Str();
                Charge(depth,key.Length);
                result.Set(key,Copy(kv.Value,depth+1));
            }
            return result;
        }
    }
}
