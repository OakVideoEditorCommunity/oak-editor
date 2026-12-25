/* Render identity is encoded in pixels, even in isolated workers. */
static OfxStatus intentEntry(const char *action,const void *handle,OfxPropertySetHandle in,OfxPropertySetHandle out)
{
    if (!strcmp(action,kOfxActionDescribe) || !strcmp(action,kOfxImageEffectActionDescribeInContext)) {
        OfxStatus st=describeFilter(handle,0,0);
        g_propSuite->propSetInt(handle,"OfxImageEffectPluginPropFieldRenderTwiceAlways",0,1);
        return st;
    }
    if (strcmp(action,kOfxImageEffectActionRender)) return mainEntry(action,handle,in,out);
    int interactive=-1,draft=-1;
    double time=0;
    char *field=NULL, *order=NULL;
    OfxImageClipHandle src=NULL,dst=NULL;
    OfxPropertySetHandle props=NULL,img=NULL,result=NULL;
    OfxImageEffectHandle inst=(OfxImageEffectHandle)handle;
    if (propGetInt(in,"OfxImageEffectPropInteractiveRenderStatus",0,&interactive) ||
        propGetInt(in,"OfxImageEffectPropRenderQualityDraft",0,&draft) ||
        propGetDouble(in,kOfxPropTime,0,&time) ||
        g_propSuite->propGetString(in,kOfxImageEffectPropFieldToRender,0,&field) ||
        g_imageEffectSuite->clipGetHandle(inst,"Source",&src,&props) ||
        g_propSuite->propGetString(props,"OfxImageClipPropFieldOrder",0,&order) ||
        g_imageEffectSuite->clipGetHandle(inst,"Output",&dst,NULL)) return kOfxStatFailed;
    int upper=!strcmp(field,kOfxImageFieldUpper);
    int lower=!strcmp(field,kOfxImageFieldLower);
    int top=!strcmp(order,kOfxImageFieldUpper);
    int bottom=!strcmp(order,kOfxImageFieldLower);
    int second=(int)(time * 2 + 0.5) & 1;
    if ((top||bottom) && ((!upper && !lower) || upper!=(top!=second))) return kOfxStatFailed;
    if (g_imageEffectSuite->clipGetImage(src,time,NULL,&img)) return kOfxStatFailed;
    int b[4]={0},stride=0;
    float *input=NULL;
    propGetPointer(img,kOfxImagePropData,0,(void **)&input);
    propGetIntN(img,kOfxImagePropBounds,4,b);
    float sample=input && b[2]>0 ? input[0] : -1.f;
    g_imageEffectSuite->clipReleaseImage(img);
    if (sample < -0.001f || g_imageEffectSuite->clipGetImage(dst,time,NULL,&result)) return kOfxStatFailed;
    void *data=NULL;
    propGetPointer(result,kOfxImagePropData,0,&data);
    propGetIntN(result,kOfxImagePropBounds,4,b);
    propGetInt(result,kOfxImagePropRowBytes,0,&stride);
    for (int y=0;data && y<b[3];y++){
        float *row=(float *)((char *)data+y*stride);
        for(int x=0;x<b[2];x++){
            if (interactive || draft) {
                row[4*x]=(float)interactive;
                row[4*x+1]=(float)draft;
                row[4*x+2]=x<b[2]/2 ? sample : (upper?0.25f:lower?0.75f:0.5f);
            } else {
                if ((top || bottom) && y<b[3]/2) {
                    row[4*x]=row[4*x+1]=row[4*x+2]=sample;
                    row[4*x+3]=1.f;
                    continue;
                }
                int bit=18*x/b[2];
                int code=bit<6?5:bit<12?(top?17:bottom?23:9):31;
                row[4*x]=row[4*x+1]=row[4*x+2]=(float)((code>>(bit%6))&1);
            }
            row[4*x+3]=1.f;
        }
    }
    g_imageEffectSuite->clipReleaseImage(result);
    return data ? kOfxStatOK : kOfxStatFailed;
}
static const OfxPlugin intentPlugin={kOfxImageEffectPluginApi,1,"org.oak.test-plugin.intent",1,0,setHost,intentEntry};
